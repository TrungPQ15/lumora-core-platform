using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Channels;

// ---- Photos and files on messaging channels (2026-12-19), handled like attachments in chat with an agent. ----

/// <summary>An attachment of an inbox message. <c>Status</c>: Ready (open it with its link), or why it was not kept.</summary>
public sealed record ChannelAttachmentResponse(Guid Id, string FileName, string ContentType, long SizeBytes, string Status);

/// <summary>A person's file for a reply; the browser uploads it to <c>UploadUrl</c>, then asks to verify it.</summary>
public sealed record CreateChannelAttachmentRequest(string FileName, string ContentType, long SizeBytes);

/// <summary>
/// A file a customer sent, as the app describes it: a Telegram file id or a Messenger download address
/// (<see cref="Source"/>), and what the app says about it. <see cref="Kind"/> is photo, file, sticker, video, audio or
/// voice; only photos, files and still stickers are downloaded.
/// </summary>
public sealed record ChannelInboundFile(string Kind, string? Source, string? FileName, string? ContentType, long? SizeBytes)
{
    public bool Downloadable => Source is not null && Kind is ChannelFileKinds.Photo or ChannelFileKinds.File or ChannelFileKinds.Sticker;
}

public static class ChannelFileKinds
{
    public const string Photo = "photo";
    public const string File = "file";
    public const string Sticker = "sticker";
    public const string Video = "video";
    public const string Audio = "audio";
    public const string Voice = "voice";
}

/// <summary>A file to send to a customer.</summary>
public sealed record ChannelOutboundFile(byte[] Bytes, string FileName, string ContentType)
{
    /// <summary>Sent as a photo (shown in the chat); anything else is sent as a document.</summary>
    public bool IsPhoto => ContentType is "image/jpeg" or "image/png";
}

/// <summary>The bytes of a customer's file, or why there are none (<c>TooLarge</c> or <c>Failed</c>).</summary>
public sealed record ChannelDownload(byte[]? Bytes, ChannelAttachmentStatus Status, string? ContentType = null)
{
    public static ChannelDownload Failed { get; } = new(null, ChannelAttachmentStatus.Failed);
    public static ChannelDownload TooLarge { get; } = new(null, ChannelAttachmentStatus.TooLarge);
}

/// <summary>
/// The rules for channel attachments: the same types, size and content checks as chat attachments
/// (<see cref="ChatAttachmentRules"/>), at most <see cref="MaxPerMessage"/> per message.
/// </summary>
public static class ChannelAttachmentRules
{
    public const int MaxPerMessage = ChatAttachmentRules.MaxPerMessage;
    /// <summary>The most files read into one reply of the agent (newest first).</summary>
    public const int MaxForAgent = ChatAttachmentRules.MaxPerMessage;
    /// <summary>Files written by the agent's code: the most sent with one reply, and their largest size.</summary>
    public const int MaxGeneratedPerReply = 5;
    public const long MaxGeneratedBytes = 25 * 1024 * 1024;
    /// <summary>Recent files of a conversation staged for files.analyze.</summary>
    public const int MaxStaged = 10;

    public static long Limit(string? contentType) =>
        contentType is null ? ChatAttachmentRules.DocumentLimit : ChatAttachmentRules.Limit(contentType);

    /// <summary>
    /// The type to keep a downloaded file as, or null when chat would not accept it: a photo's type is read from its
    /// bytes, a file's from its name (checked against its bytes later).
    /// </summary>
    public static string? ContentTypeFor(string fileName, byte[] bytes, bool photo)
    {
        if (photo || ChatAttachmentRules.ContentTypeFor(fileName) is null)
            return Sniff(bytes) is { } sniffed && ChatAttachmentRules.ContentTypeFor(Extension(sniffed)) is not null
                ? sniffed
                : null;
        return ChatAttachmentRules.ContentTypeFor(fileName);
    }

    /// <summary>The type the bytes start with: JPEG, PNG, WebP, GIF or PDF.</summary>
    public static string? Sniff(byte[] bytes)
    {
        var span = bytes.AsSpan();
        if (span.StartsWith(new byte[] { 0xff, 0xd8, 0xff })) return "image/jpeg";
        if (span.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return "image/png";
        if (bytes.Length >= 12 && span[..4].SequenceEqual("RIFF"u8) && span.Slice(8, 4).SequenceEqual("WEBP"u8)) return "image/webp";
        if (span.StartsWith("GIF8"u8)) return "image/gif";
        if (span.StartsWith("%PDF-"u8)) return "application/pdf";
        return null;
    }

    public static string Extension(string contentType) => contentType switch
    {
        "image/jpeg" => "photo.jpg",
        "image/png" => "photo.png",
        "image/webp" => "photo.webp",
        "image/gif" => "photo.gif",
        "application/pdf" => "file.pdf",
        _ => "file"
    };

    /// <summary>
    /// A plain file name: no folders or control characters, at most <see cref="ChannelAttachmentEntity.MaxFileNameLength"/>
    /// characters (the extension kept). <paramref name="fallback"/> when nothing is left.
    /// </summary>
    public static string SafeName(string? fileName, string fallback)
    {
        var name = new string(Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/'))
            .Where(character => !char.IsControl(character)).ToArray()).Trim();
        if (name.Length == 0 || name is "." or "..") return fallback;
        if (name.Length <= ChannelAttachmentEntity.MaxFileNameLength) return name;
        var extension = Path.GetExtension(name);
        if (extension.Length > 20) extension = string.Empty;
        return name[..(ChannelAttachmentEntity.MaxFileNameLength - extension.Length)] + extension;
    }

    /// <summary>
    /// The name to keep a file as: its own when its extension stands for <paramref name="contentType"/>, otherwise with
    /// that type's extension (a photo has no name; a PDF may come without ".pdf").
    /// </summary>
    public static string NameFor(string? fileName, string contentType)
    {
        var fallback = Extension(contentType);
        var name = SafeName(fileName, fallback);
        if (ChatAttachmentRules.ContentTypeFor(name) == contentType) return name;
        return SafeName(Path.GetFileNameWithoutExtension(name) + Path.GetExtension(fallback), fallback);
    }

    public static ChannelAttachmentResponse Response(ChannelAttachmentEntity attachment) =>
        new(attachment.Id, attachment.FileName, attachment.ContentType, attachment.SizeBytes, attachment.Status.ToString());
}

public static class ChannelAttachmentErrors
{
    public static readonly AppError NotFound = new("CHANNEL_ATTACHMENT_NOT_FOUND", "The file was not found.", ErrorType.NotFound);
    public static readonly AppError Invalid = new("CHANNEL_ATTACHMENT_INVALID",
        "This file cannot be sent: check its type and size (up to 10 MB).", ErrorType.Validation);
    public static readonly AppError TooMany = new("CHANNEL_ATTACHMENT_TOO_MANY", "Send at most 5 files at once.",
        ErrorType.Validation);
    public static readonly AppError StorageUnavailable = new("CHANNEL_ATTACHMENT_STORAGE_UNAVAILABLE",
        "Files cannot be stored right now. Try again later.", ErrorType.Failure);
}

/// <summary>
/// Where channel files are kept: the private Files store that chat attachments use, the provider's file staging for
/// files.analyze, and the files the agent's code writes. One port, so the channel service can be tested without storage.
/// </summary>
public interface IChannelFileStore
{
    /// <summary>Keeps bytes as a file of the tenant (added to the unit of work; the caller saves).</summary>
    Task<FileEntity> StoreAsync(Guid tenantId, Guid userId, string fileName, string contentType, byte[] bytes,
        CancellationToken cancellationToken);
    /// <summary>Removes the bytes of a file stored here whose record was then not saved.</summary>
    Task DiscardAsync(FileEntity file, CancellationToken cancellationToken);
    Task<byte[]?> ReadAsync(Guid tenantId, Guid fileId, long maxBytes, CancellationToken cancellationToken);

    /// <summary>A pending file and a short-lived create-only address the browser uploads it to.</summary>
    (FileEntity File, string UploadUrl) CreateUpload(Guid tenantId, Guid userId, string fileName, string contentType, long sizeBytes,
        DateTimeOffset expiresAt);
    /// <summary>
    /// Checks an upload (size, type, content), removes photo metadata and completes the file; false when it is not
    /// what was granted.
    /// </summary>
    Task<bool> VerifyUploadAsync(FileEntity file, CancellationToken cancellationToken);
    /// <summary>A read-only link that expires after <see cref="ChatAttachmentRules.ReadLinkLifetime"/>.</summary>
    ChatAttachmentLink Link(FileEntity file);

    /// <summary>Uploads the file to the provider for files.analyze; its provider file id, or null when that failed.</summary>
    Task<string?> StageAsync(Guid tenantId, Guid fileId, string fileName, long maxBytes, CancellationToken cancellationToken);
    /// <summary>The bytes of a file the agent's code wrote, or null when it cannot be read.</summary>
    Task<byte[]?> DownloadGeneratedAsync(string containerId, string fileId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AgentChatGeneratedFile>> ListWrittenAsync(string containerId, int maxFiles, CancellationToken cancellationToken);

    /// <summary>
    /// After their records are gone: releases the files no record uses any more and deletes the provider copies.
    /// Best effort; failures are logged.
    /// </summary>
    Task ReleaseAsync(IReadOnlyCollection<(Guid TenantId, Guid FileId)> files, IReadOnlyCollection<string> providerFileIds,
        CancellationToken cancellationToken);
}
