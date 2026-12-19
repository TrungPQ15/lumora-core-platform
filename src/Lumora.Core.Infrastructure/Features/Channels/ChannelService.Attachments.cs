using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Channels;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Infrastructure.Features.Channels;

/// <summary>
/// Photos and files on messaging channels (2026-12-19), handled like attachments in chat with an agent: what the
/// customer sends is kept in Files (same types, 10 MB limit, content checks, photo metadata removed); the agent sees
/// photos, PDF and text, and opens other files with files.analyze; the files its code writes are sent to the customer;
/// a person in the inbox sees every file and attaches their own to a reply. A file that cannot be kept (a video, a voice
/// note, too large) stays in the history with the reason, so nobody thinks it was lost.
/// </summary>
public sealed partial class ChannelService
{
    /// <summary>Unsent uploads of a person in one conversation; older ones are removed when they upload again.</summary>
    public const int MaxUnsentUploads = 20;
    public static readonly TimeSpan UnsentUploadLifetime = TimeSpan.FromDays(1);

    private sealed record ReceivedFile(ChannelAttachmentEntity Attachment, FileEntity? File);

    // ---------------- What the apps send ----------------

    // One file per Telegram message (an album arrives as several messages). Animations also carry a "document", so the
    // specific kinds are read first.
    internal static IReadOnlyList<ChannelInboundFile> TelegramFiles(JsonElement message)
    {
        if (message.TryGetProperty("photo", out var photo) && photo.ValueKind == JsonValueKind.Array)
        {
            // The sizes of one photo, smallest first: the largest one Lumora may keep.
            var sizes = photo.EnumerateArray().Where(size => size.ValueKind == JsonValueKind.Object).ToArray();
            var chosen = sizes.LastOrDefault(size => JsonNumber(size, "file_size") is null or <= ChatAttachmentRules.ImageLimit);
            if (chosen.ValueKind != JsonValueKind.Object && sizes.Length > 0) chosen = sizes[0];
            return chosen.ValueKind == JsonValueKind.Object
                ? [new(ChannelFileKinds.Photo, JsonText(chosen, "file_id"), null, null, JsonNumber(chosen, "file_size"))]
                : [];
        }
        foreach (var (property, kind) in new[]
                 {
                     ("animation", ChannelFileKinds.Video), ("video", ChannelFileKinds.Video), ("video_note", ChannelFileKinds.Video),
                     ("voice", ChannelFileKinds.Voice), ("audio", ChannelFileKinds.Audio)
                 })
            if (message.TryGetProperty(property, out var media) && media.ValueKind == JsonValueKind.Object)
                return [new(kind, null, JsonText(media, "file_name"), JsonText(media, "mime_type"), JsonNumber(media, "file_size"))];
        if (message.TryGetProperty("sticker", out var sticker) && sticker.ValueKind == JsonValueKind.Object)
        {
            // Animated and video stickers are not pictures the agent can see.
            var still = !JsonFlag(sticker, "is_animated") && !JsonFlag(sticker, "is_video");
            return [new(ChannelFileKinds.Sticker, still ? JsonText(sticker, "file_id") : null, null, null, JsonNumber(sticker, "file_size"))];
        }
        if (message.TryGetProperty("document", out var document) && document.ValueKind == JsonValueKind.Object)
            return [new(ChannelFileKinds.File, JsonText(document, "file_id"), JsonText(document, "file_name"),
                JsonText(document, "mime_type"), JsonNumber(document, "file_size"))];
        return [];
    }

    // Messenger gives a download address per attachment; a shared link, location or template is not a file.
    internal static IReadOnlyList<ChannelInboundFile> MessengerFiles(JsonElement message)
    {
        if (!message.TryGetProperty("attachments", out var attachments) || attachments.ValueKind != JsonValueKind.Array) return [];
        var result = new List<ChannelInboundFile>();
        foreach (var attachment in attachments.EnumerateArray())
        {
            if (attachment.ValueKind != JsonValueKind.Object) continue;
            var payload = attachment.TryGetProperty("payload", out var value) && value.ValueKind == JsonValueKind.Object ? value : default;
            var url = payload.ValueKind == JsonValueKind.Object ? JsonText(payload, "url") : null;
            var kind = JsonText(attachment, "type") switch
            {
                "image" => payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("sticker_id", out _)
                    ? ChannelFileKinds.Sticker
                    : ChannelFileKinds.Photo,
                "file" => ChannelFileKinds.File,
                "video" => ChannelFileKinds.Video,
                "audio" => ChannelFileKinds.Audio,
                _ => null
            };
            if (kind is null) continue;
            result.Add(new(kind, kind is ChannelFileKinds.Video or ChannelFileKinds.Audio ? null : url,
                kind == ChannelFileKinds.File ? NameFromUrl(url) : null, null, null));
        }
        return result;
    }

    private static string? NameFromUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath)) : null;

    private static string? JsonText(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? JsonNumber(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : null;

    private static bool JsonFlag(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    // ---------------- Keeping what the customer sent ----------------

    // Downloaded before the message is saved, so the reply that the save announces already has the files. The stored
    // bytes are removed again when the save fails (DiscardReceivedAsync).
    private async Task<IReadOnlyList<ReceivedFile>> ReceiveFilesAsync(AgentChannelEntity channel,
        IReadOnlyList<ChannelInboundFile> inbound, CancellationToken cancellationToken)
    {
        if (inbound.Count == 0) return [];
        var token = files is null ? null : secrets.Unprotect(channel.ProtectedToken);
        var received = new List<ReceivedFile>();
        foreach (var file in inbound.Take(ChannelAttachmentRules.MaxPerMessage))
        {
            var attachment = new ChannelAttachmentEntity
            {
                TenantId = channel.TenantId,
                AgentId = channel.AgentId,
                FileName = ChannelAttachmentRules.SafeName(file.FileName, file.Kind),
                ContentType = Clip(file.ContentType, ChannelAttachmentEntity.MaxContentTypeLength) ?? string.Empty,
                SizeBytes = Math.Max(0, file.SizeBytes ?? 0),
                CreatedAt = Now
            };
            FileEntity? stored = null;
            if (!file.Downloadable) attachment.Status = ChannelAttachmentStatus.Unsupported;
            else if (file.SizeBytes > ChatAttachmentRules.DocumentLimit) attachment.Status = ChannelAttachmentStatus.TooLarge;
            else if (token is null) attachment.Status = ChannelAttachmentStatus.Failed;
            else
            {
                var download = await platform.DownloadAsync(channel.Kind, token, file, ChatAttachmentRules.DocumentLimit, cancellationToken);
                if (download.Bytes is { Length: > 0 } bytes) stored = await KeepAsync(channel, attachment, file, bytes, cancellationToken);
                else attachment.Status = download.Status == ChannelAttachmentStatus.Ready ? ChannelAttachmentStatus.Failed : download.Status;
            }
            received.Add(new(attachment, stored));
        }
        return received;
    }

    // The checks of a chat upload: a type chat accepts (a photo's read from its bytes), content that matches it, the
    // size limit. Anything else is recorded as unsupported, without its bytes.
    private async Task<FileEntity?> KeepAsync(AgentChannelEntity channel, ChannelAttachmentEntity attachment, ChannelInboundFile file,
        byte[] bytes, CancellationToken cancellationToken)
    {
        var photo = file.Kind is ChannelFileKinds.Photo or ChannelFileKinds.Sticker;
        var type = ChannelAttachmentRules.ContentTypeFor(file.FileName ?? string.Empty, bytes, photo);
        if (type is null || !ChatAttachmentRules.ValidContent(bytes, type))
        {
            attachment.Status = ChannelAttachmentStatus.Unsupported;
            return null;
        }
        if (bytes.LongLength > ChatAttachmentRules.Limit(type))
        {
            attachment.Status = ChannelAttachmentStatus.TooLarge;
            return null;
        }
        // A photo or sticker has no name: it is called after what it is ("sticker.webp").
        var name = ChannelAttachmentRules.NameFor(file.FileName ?? file.Kind, type);
        try
        {
            var stored = await files!.StoreAsync(channel.TenantId, channel.OwnerUserId, name, type, bytes, cancellationToken);
            attachment.FileName = name;
            attachment.ContentType = type;
            attachment.SizeBytes = stored.SizeBytes;
            attachment.FileId = stored.Id;
            attachment.File = stored;
            attachment.Status = ChannelAttachmentStatus.Ready;
            return stored;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("A channel file could not be stored. ChannelId={ChannelId}, ErrorType={ErrorType}", channel.Id,
                exception.GetType().Name);
            attachment.Status = ChannelAttachmentStatus.Failed;
            return null;
        }
    }

    private void AddAttachments(ChannelMessageEntity message, IEnumerable<ChannelAttachmentEntity> attachments)
    {
        foreach (var attachment in attachments)
        {
            attachment.ConversationId = message.ConversationId;
            attachment.MessageId = message.Id;
            if (db.Entry(attachment).State == EntityState.Detached) db.Add(attachment);
        }
    }

    private async Task DiscardReceivedAsync(IEnumerable<ReceivedFile> received)
    {
        if (files is null) return;
        foreach (var file in received.Select(item => item.File).OfType<FileEntity>())
            await files.DiscardAsync(file, CancellationToken.None);
    }

    // ---------------- The agent's files ----------------

    /// <summary>
    /// The transcript with each message's files, the newest photos, PDF and text for the model, and (when the agent uses
    /// files.analyze) the newest files staged with the provider. A staged copy is remembered on the attachment and
    /// saved with the reply.
    /// </summary>
    private async Task<(IReadOnlyList<ChannelTranscriptLine> Transcript, IReadOnlyList<ChatAttachmentContent> Attachments,
        IReadOnlyList<OntologyStagedFile> Staged)> AgentFilesAsync(AgentEntity agent, ChannelConversationEntity conversation,
        IReadOnlyList<ChannelMessageEntity> history, CancellationToken cancellationToken)
    {
        var messageIds = history.Select(message => message.Id).ToArray();
        var attachments = await db.Set<ChannelAttachmentEntity>().AsTracking()
            .Where(item => item.ConversationId == conversation.Id && item.MessageId != null && messageIds.Contains(item.MessageId.Value))
            .OrderBy(item => item.CreatedAt)
            .ToListAsync(cancellationToken);
        var inline = new List<ChatAttachmentContent>();
        var staged = new List<OntologyStagedFile>();
        var attached = new HashSet<Guid>();
        var analyzable = new HashSet<Guid>();
        if (files is not null && attachments.Count > 0)
        {
            var ready = attachments.Where(item => item.Status == ChannelAttachmentStatus.Ready && item.FileId is not null)
                .OrderByDescending(item => item.CreatedAt).ToArray();
            foreach (var item in ready.Where(item => ChatAttachmentRules.IsInlineReadable(item.ContentType)))
            {
                if (inline.Count >= ChannelAttachmentRules.MaxForAgent) break;
                var bytes = await files.ReadAsync(item.TenantId, item.FileId!.Value, ChatAttachmentRules.Limit(item.ContentType),
                    cancellationToken);
                if (bytes is null) continue;
                inline.Add(new(bytes, item.FileName, item.ContentType));
                attached.Add(item.Id);
            }
            inline.Reverse();
            if (agent.OntologyFunctions.Any(function => function.FunctionApiName == OntologyFunctionApiNames.FilesAnalyze))
                foreach (var item in ready.Take(ChannelAttachmentRules.MaxStaged))
                {
                    if (item.ProviderFileId is null &&
                        await files.StageAsync(item.TenantId, item.FileId!.Value, item.FileName, ChannelAttachmentRules.MaxGeneratedBytes,
                            cancellationToken) is { } providerFileId)
                    {
                        item.ProviderFileId = providerFileId;
                        item.ProviderFileStagedAt = Now;
                    }
                    if (item.ProviderFileId is null) continue;
                    staged.Add(new(item.Id, item.FileName, item.ContentType, item.ProviderFileId));
                    analyzable.Add(item.Id);
                }
        }
        var byMessage = attachments.ToLookup(item => item.MessageId!.Value);
        var transcript = history.Select(message =>
        {
            var messageFiles = byMessage[message.Id].Select(item => new ChannelTranscriptFile(item.FileName, item.ContentType,
                item.Status != ChannelAttachmentStatus.Ready ? ChannelFileUse.NotKept
                : attached.Contains(item.Id) ? ChannelFileUse.Attached
                : analyzable.Contains(item.Id) ? ChannelFileUse.Analyzable
                : ChannelFileUse.Unreadable)).ToArray();
            return new ChannelTranscriptLine(message.Author, message.Text, message.Kind, messageFiles.Length > 0 ? messageFiles : null);
        }).ToArray();
        return (transcript, inline, staged);
    }

    // As in chat (ChatGeneratedFileService): the files the answer names, or else the files the code wrote, kept in Files
    // and sent after the text. A file that cannot be read or stored is skipped and logged; the answer still goes out.
    private async Task<IReadOnlyList<(ChannelAttachmentEntity Attachment, ChannelOutboundFile File)>> GeneratedFilesAsync(
        ChannelConversationEntity conversation, ChannelAgentReply reply, CancellationToken cancellationToken)
    {
        if (files is null || !reply.HasFiles) return [];
        var candidates = reply.GeneratedFiles is { Count: > 0 } cited ? cited : await WrittenAsync(reply.CodeContainers, cancellationToken);
        var result = new List<(ChannelAttachmentEntity, ChannelOutboundFile)>();
        foreach (var file in candidates.Take(ChannelAttachmentRules.MaxGeneratedPerReply))
        {
            var name = GeneratedFileTypes.SafeName(file.FileName);
            if (name is null) continue;
            var bytes = await files.DownloadGeneratedAsync(file.ContainerId, file.FileId, cancellationToken);
            if (bytes is not { Length: > 0 }) continue;
            var type = GeneratedFileTypes.ContentTypeFor(name, bytes);
            FileEntity stored;
            try
            {
                stored = await files.StoreAsync(conversation.TenantId, conversation.Channel.OwnerUserId, name, type, bytes, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("A file the agent wrote could not be stored. ConversationId={ConversationId}, ErrorType={ErrorType}",
                    conversation.Id, exception.GetType().Name);
                continue;
            }
            result.Add((new ChannelAttachmentEntity
            {
                TenantId = conversation.TenantId,
                AgentId = conversation.AgentId,
                FileName = name,
                ContentType = Clip(type, ChannelAttachmentEntity.MaxContentTypeLength)!,
                SizeBytes = stored.SizeBytes,
                FileId = stored.Id,
                File = stored,
                Status = ChannelAttachmentStatus.Ready,
                CreatedAt = Now
            }, new ChannelOutboundFile(bytes, name, type)));
        }
        return result;
    }

    private async Task<IReadOnlyList<AgentChatGeneratedFile>> WrittenAsync(IReadOnlyList<string>? containers,
        CancellationToken cancellationToken)
    {
        var written = new List<AgentChatGeneratedFile>();
        foreach (var container in containers ?? [])
        {
            if (written.Count >= ChannelAttachmentRules.MaxGeneratedPerReply) break;
            written.AddRange(await files!.ListWrittenAsync(container, ChannelAttachmentRules.MaxGeneratedPerReply - written.Count,
                cancellationToken));
        }
        return written;
    }

    private async Task<ChannelSendResult> SendFilesAsync(AgentChannelEntity channel, string recipient,
        IEnumerable<ChannelOutboundFile> outgoing, CancellationToken cancellationToken)
    {
        var token = secrets.Unprotect(channel.ProtectedToken);
        if (token is null) return new(false, "TokenUnreadable");
        foreach (var file in outgoing)
        {
            var result = await platform.SendFileAsync(channel.Kind, token, channel.ExternalId, recipient, file, cancellationToken);
            channel.LastError = result.Sent ? null : Clip(result.Error, 500);
            if (!result.Sent) return result;
        }
        return new(true);
    }

    // ---------------- A person's files in the inbox ----------------

    public async Task<Result<ChatAttachmentUploadResponse>> CreateAttachmentAsync(Guid tenantId, Guid userId, Guid conversationId,
        CreateChannelAttachmentRequest request, CancellationToken cancellationToken)
    {
        if (!ChatAttachmentRules.IsValidRequest(request.FileName, request.ContentType, request.SizeBytes))
            return Result<ChatAttachmentUploadResponse>.Failure(ChannelAttachmentErrors.Invalid);
        if (files is null) return Result<ChatAttachmentUploadResponse>.Failure(ChannelAttachmentErrors.StorageUnavailable);
        var conversation = await db.Set<ChannelConversationEntity>().AsNoTracking().Include(item => item.Channel)
            .FirstOrDefaultAsync(item => item.Id == conversationId && item.TenantId == tenantId, cancellationToken);
        if (conversation is null) return Result<ChatAttachmentUploadResponse>.Failure(ChannelErrors.ConversationNotFound);
        if (!conversation.Channel.IsEnabled) return Result<ChatAttachmentUploadResponse>.Failure(ChannelErrors.NotFound);

        // Uploads never sent are removed when the same person uploads again.
        var unsent = await db.Set<ChannelAttachmentEntity>().AsTracking()
            .Where(item => item.ConversationId == conversationId && item.UploadedByUserId == userId && item.MessageId == null)
            .OrderBy(item => item.CreatedAt)
            .ToListAsync(cancellationToken);
        var stale = unsent.Where(item => item.CreatedAt < Now - UnsentUploadLifetime).ToArray();
        if (unsent.Count - stale.Length >= MaxUnsentUploads)
            return Result<ChatAttachmentUploadResponse>.Failure(ChannelAttachmentErrors.TooMany);

        var expiresAt = Now.Add(ChatAttachmentRules.UploadLifetime);
        var name = request.FileName.Trim();
        var (file, uploadUrl) = files.CreateUpload(tenantId, userId, name, request.ContentType, request.SizeBytes,
            new DateTimeOffset(expiresAt, TimeSpan.Zero));
        var attachment = new ChannelAttachmentEntity
        {
            TenantId = tenantId,
            ConversationId = conversationId,
            AgentId = conversation.AgentId,
            FileName = name,
            ContentType = request.ContentType,
            SizeBytes = request.SizeBytes,
            Status = ChannelAttachmentStatus.Pending,
            UploadedByUserId = userId,
            UploadExpiresAt = expiresAt,
            FileId = file.Id,
            File = file,
            CreatedAt = Now
        };
        db.Add(attachment);
        db.RemoveRange(stale);
        await db.SaveChangesAsync(cancellationToken);
        await ReleaseAsync(stale, cancellationToken);
        return Result<ChatAttachmentUploadResponse>.Success(new(attachment.Id, uploadUrl, new DateTimeOffset(expiresAt, TimeSpan.Zero)));
    }

    public async Task<Result<ChannelAttachmentResponse>> VerifyAttachmentAsync(Guid tenantId, Guid userId, Guid conversationId,
        Guid attachmentId, CancellationToken cancellationToken)
    {
        var item = await UnsentAsync(tenantId, userId, conversationId, attachmentId, cancellationToken);
        if (item?.File is null || files is null) return Result<ChannelAttachmentResponse>.Failure(ChannelAttachmentErrors.NotFound);
        if (item.Status == ChannelAttachmentStatus.Ready)
            return Result<ChannelAttachmentResponse>.Success(ChannelAttachmentRules.Response(item));
        if (item.Status != ChannelAttachmentStatus.Pending || item.UploadExpiresAt?.Add(ChatAttachmentRules.VerifyGrace) < Now ||
            !await files.VerifyUploadAsync(item.File, cancellationToken))
            return Result<ChannelAttachmentResponse>.Failure(ChannelAttachmentErrors.Invalid);
        item.Status = ChannelAttachmentStatus.Ready;
        item.SizeBytes = item.File.SizeBytes;
        await db.SaveChangesAsync(cancellationToken);
        return Result<ChannelAttachmentResponse>.Success(ChannelAttachmentRules.Response(item));
    }

    public async Task<Result> DeleteAttachmentAsync(Guid tenantId, Guid userId, Guid conversationId, Guid attachmentId,
        CancellationToken cancellationToken)
    {
        var item = await UnsentAsync(tenantId, userId, conversationId, attachmentId, cancellationToken);
        if (item is null) return Result.Failure(ChannelAttachmentErrors.NotFound);
        db.Remove(item);
        await db.SaveChangesAsync(cancellationToken);
        await ReleaseAsync([item], cancellationToken);
        return Result.Success();
    }

    public async Task<Result<ChatAttachmentLink>> LinkAttachmentAsync(Guid tenantId, Guid conversationId, Guid attachmentId,
        CancellationToken cancellationToken)
    {
        var item = await db.Set<ChannelAttachmentEntity>().AsNoTracking().Include(attachment => attachment.File)
            .FirstOrDefaultAsync(attachment => attachment.Id == attachmentId && attachment.TenantId == tenantId &&
                attachment.ConversationId == conversationId && attachment.Status == ChannelAttachmentStatus.Ready, cancellationToken);
        if (item?.File is not { Status: FileStatus.Available } file || files is null)
            return Result<ChatAttachmentLink>.Failure(ChannelAttachmentErrors.NotFound);
        return Result<ChatAttachmentLink>.Success(files.Link(file));
    }

    private Task<ChannelAttachmentEntity?> UnsentAsync(Guid tenantId, Guid userId, Guid conversationId, Guid attachmentId,
        CancellationToken cancellationToken) =>
        db.Set<ChannelAttachmentEntity>().AsTracking().Include(item => item.File)
            .FirstOrDefaultAsync(item => item.Id == attachmentId && item.TenantId == tenantId && item.ConversationId == conversationId &&
                item.UploadedByUserId == userId && item.MessageId == null, cancellationToken);

    /// <summary>A person's verified uploads for a reply, in the order given; null when one is not theirs or not ready.</summary>
    private async Task<IReadOnlyList<(ChannelAttachmentEntity Attachment, ChannelOutboundFile File)>?> ReplyFilesAsync(
        Guid tenantId, Guid userId, Guid conversationId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return [];
        if (files is null) return null;
        var wanted = ids.ToArray();
        var uploads = await db.Set<ChannelAttachmentEntity>().AsTracking()
            .Where(item => wanted.Contains(item.Id) && item.TenantId == tenantId && item.ConversationId == conversationId &&
                item.UploadedByUserId == userId && item.MessageId == null && item.Status == ChannelAttachmentStatus.Ready &&
                item.FileId != null)
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var result = new List<(ChannelAttachmentEntity, ChannelOutboundFile)>();
        foreach (var id in ids)
        {
            if (!uploads.TryGetValue(id, out var item) ||
                await files.ReadAsync(tenantId, item.FileId!.Value, ChatAttachmentRules.Limit(item.ContentType), cancellationToken)
                    is not { } bytes)
                return null;
            result.Add((item, new ChannelOutboundFile(bytes, item.FileName, item.ContentType)));
        }
        return result;
    }

    // ---------------- Removing files with their records ----------------

    /// <summary>The kept files of a channel's conversations, read before the channel is deleted (its rows cascade).</summary>
    private async Task<IReadOnlyList<ChannelAttachmentEntity>> ChannelFilesAsync(Guid tenantId, Guid channelId,
        CancellationToken cancellationToken) =>
        await db.Set<ChannelAttachmentEntity>().AsNoTracking()
            .Where(item => item.TenantId == tenantId && (item.FileId != null || item.ProviderFileId != null) &&
                db.Set<ChannelConversationEntity>().Any(conversation => conversation.Id == item.ConversationId &&
                    conversation.ChannelId == channelId))
            .ToListAsync(cancellationToken);

    private Task ReleaseAsync(IReadOnlyCollection<ChannelAttachmentEntity> removed, CancellationToken cancellationToken) =>
        files is null || removed.Count == 0
            ? Task.CompletedTask
            : files.ReleaseAsync(
                removed.Where(item => item.FileId is not null).Select(item => (item.TenantId, item.FileId!.Value)).ToArray(),
                removed.Select(item => item.ProviderFileId).OfType<string>().ToArray(), cancellationToken);
}
