using System.Text;
using System.Text.Json;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Channels;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>2026-12-19: photos and files on Telegram and Messenger work like attachments in chat with an agent.</summary>
public sealed partial class ChannelServiceTests
{
    private static readonly byte[] Png = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\nprice list");
    private static readonly byte[] Gif = Encoding.ASCII.GetBytes("GIF89a....");
    private static readonly byte[] Workbook = [.. "PK\u0003\u0004"u8, .. "....xl/workbook.xml...."u8];

    [Fact]
    public async Task A_customer_photo_is_kept_in_files_and_shown_to_the_agent()
    {
        using var fixture = new Fixture();
        var channel = await fixture.ConnectTelegramAsync();
        fixture.Platform.Downloads["large"] = Png;
        var update = TelegramMedia(9, new
        {
            photo = new object[]
            {
                new { file_id = "small", file_size = 100 }, new { file_id = "large", file_size = 2_000 },
                new { file_id = "huge", file_size = 20_000_000 }
            },
            caption = "Is this bike free tomorrow?"
        });
        Assert.True(await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, update, default));

        // The largest size within the 10 MB limit is downloaded.
        Assert.Equal("large", fixture.Platform.Requested.Single().Source);
        var attachment = await fixture.Db.Set<ChannelAttachmentEntity>().SingleAsync();
        Assert.Equal((ChannelAttachmentStatus.Ready, "photo.png", "image/png"), (attachment.Status, attachment.FileName, attachment.ContentType));
        Assert.Equal(Png, fixture.Files.Stored[attachment.FileId!.Value]);
        var message = await fixture.Db.Set<ChannelMessageEntity>().SingleAsync();
        Assert.Equal((message.Id, ChannelMessageKind.Attachment, "Is this bike free tomorrow?"),
            (attachment.MessageId!.Value, message.Kind, message.Text));

        await fixture.Service.RunNextAsync("test", default);
        var seen = fixture.Responder.Seen!;
        var given = Assert.Single(seen.Attachments!);
        Assert.Equal(("photo.png", "image/png", Png), (given.FileName, given.ContentType, given.Bytes));
        Assert.Empty(seen.StagedFiles!);
        Assert.Contains("Customer: [photo \"photo.png\", attached] Is this bike free tomorrow?",
            ChannelAgentResponder.TranscriptMessage(seen));

        var detail = (await fixture.Service.GetAsync(fixture.TenantId, message.ConversationId, default)).Value!;
        var shown = Assert.Single(detail.Messages.Single(item => item.Author == "Customer").Attachments!);
        Assert.Equal((attachment.Id, "photo.png", "Ready"), (shown.Id, shown.FileName, shown.Status));
        Assert.True((await fixture.Service.LinkAttachmentAsync(fixture.TenantId, message.ConversationId, attachment.Id, default)).IsSuccess);
        Assert.Equal(ChannelAttachmentErrors.NotFound,
            (await fixture.Service.LinkAttachmentAsync(Guid.NewGuid(), message.ConversationId, attachment.Id, default)).Error);
    }

    [Fact]
    public async Task Files_chat_would_refuse_stay_in_the_history_with_the_reason()
    {
        using var fixture = new Fixture();
        var channel = await fixture.ConnectTelegramAsync();
        fixture.Platform.Downloads["gif"] = Gif;
        fixture.Platform.Downloads["scan"] = Pdf;
        fixture.Platform.Downloads["still"] = Png;
        var updates = new[]
        {
            TelegramMedia(1, new { voice = new { file_id = "voice", mime_type = "audio/ogg", file_size = 3_000 } }),
            TelegramMedia(2, new { document = new { file_id = "manual", file_name = "manual.pdf", file_size = 30_000_000 } }),
            TelegramMedia(3, new { document = new { file_id = "gif", file_name = "funny.gif", file_size = 10 } }),
            TelegramMedia(4, new { sticker = new { file_id = "animated", is_animated = true, is_video = false } }),
            // A PDF sent without its extension is kept with it.
            TelegramMedia(5, new { document = new { file_id = "scan", file_name = "scan", file_size = 20 } }),
            // A still sticker is kept as an image, named after what it is.
            TelegramMedia(6, new { sticker = new { file_id = "still", is_animated = false, is_video = false } })
        };
        foreach (var update in updates)
            Assert.True(await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, update, default));

        // Voice notes, animated stickers and files over the limit are not downloaded at all.
        Assert.Equal(["gif", "scan", "still"], fixture.Platform.Requested.Select(file => file.Source));
        var kept = await fixture.Db.Set<ChannelAttachmentEntity>().OrderBy(item => item.CreatedAt).ToListAsync();
        Assert.Equal([ChannelAttachmentStatus.Unsupported, ChannelAttachmentStatus.TooLarge, ChannelAttachmentStatus.Unsupported,
            ChannelAttachmentStatus.Unsupported, ChannelAttachmentStatus.Ready, ChannelAttachmentStatus.Ready], kept.Select(item => item.Status));
        Assert.Equal(("scan.pdf", "application/pdf"), (kept[4].FileName, kept[4].ContentType));
        Assert.Equal(("sticker.png", "image/png"), (kept[5].FileName, kept[5].ContentType));
        Assert.Equal(2, fixture.Files.Stored.Count);
        Assert.All(kept.Take(4), item => Assert.Null(item.FileId));

        await fixture.Service.RunNextAsync("test", default);
        var transcript = ChannelAgentResponder.TranscriptMessage(fixture.Responder.Seen!);
        Assert.Contains("Customer: [\"voice\", you cannot see it]", transcript);
        Assert.Contains("Customer: [\"manual.pdf\", you cannot see it]", transcript);
        Assert.Contains("Customer: [file \"scan.pdf\", attached]", transcript);
    }

    [Fact]
    public async Task A_messenger_spreadsheet_is_staged_once_for_files_analyze()
    {
        using var fixture = new Fixture();
        fixture.Db.Add(new AgentOntologyFunctionEntity
        {
            TenantId = fixture.TenantId,
            AgentId = fixture.AgentId,
            FunctionApiName = OntologyFunctionApiNames.FilesAnalyze
        });
        await fixture.Db.SaveChangesAsync();
        Assert.True((await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId,
            new("messenger", "page-token", "1234567890"), default)).IsSuccess);
        const string url = "https://cdn.fbsbx.com/v/t59/prices%202026.xlsx?token=1";
        fixture.Platform.Downloads[url] = Workbook;
        var body = Encoding.UTF8.GetBytes($$$"""
            {"object":"page","entry":[{"id":"1234567890","messaging":[
              {"sender":{"id":"555"},"recipient":{"id":"1234567890"},"timestamp":1,
               "message":{"mid":"m1","attachments":[{"type":"file","payload":{"url":"{{{url}}}"}},
                                                    {"type":"fallback","payload":{"url":"https://example.com"}}]}}]}]}
            """);
        Assert.True(await fixture.Service.HandleMessengerAsync(Sign(body), body, default));

        var attachment = await fixture.Db.Set<ChannelAttachmentEntity>().SingleAsync();
        Assert.Equal(("prices 2026.xlsx", ChatAttachmentContentTypes.Excel, ChannelAttachmentStatus.Ready),
            (attachment.FileName, attachment.ContentType, attachment.Status));
        await fixture.Service.RunNextAsync("test", default);

        var seen = fixture.Responder.Seen!;
        Assert.Empty(seen.Attachments!);
        var staged = Assert.Single(seen.StagedFiles!);
        Assert.Equal(($"provider-{attachment.FileId}", "prices 2026.xlsx"), (staged.ProviderFileId, staged.FileName));
        Assert.Contains("Customer: [file \"prices 2026.xlsx\", open it with files.analyze]", ChannelAgentResponder.TranscriptMessage(seen));
        Assert.Equal($"provider-{attachment.FileId}",
            (await fixture.Db.Set<ChannelAttachmentEntity>().AsNoTracking().SingleAsync()).ProviderFileId);

        // The next reply reuses the staged copy.
        var again = Encoding.UTF8.GetBytes("""
            {"object":"page","entry":[{"id":"1234567890","messaging":[
              {"sender":{"id":"555"},"recipient":{"id":"1234567890"},"timestamp":2,"message":{"mid":"m2","text":"Total?"}}]}]}
            """);
        await fixture.Service.HandleMessengerAsync(Sign(again), again, default);
        await fixture.Service.RunNextAsync("test", default);
        Assert.Single(fixture.Files.StagedFileIds);
        Assert.Single(fixture.Responder.Seen!.StagedFiles!);
    }

    [Fact]
    public async Task Files_the_agent_writes_are_kept_and_sent_after_its_text()
    {
        using var fixture = new Fixture();
        var channel = await fixture.ConnectTelegramAsync();
        await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, TelegramUpdate(1, "Send me a quote"), default);
        fixture.Files.Generated["cfile_1"] = Pdf;
        fixture.Responder.Next = new("Here is your quote.", false, null, [new("cntr_1", "cfile_1", "quote.pdf")], ["cntr_1"]);
        await fixture.Service.RunNextAsync("test", default);

        Assert.Equal("Here is your quote.", fixture.Platform.Sent.Single().Text);
        var sent = fixture.Platform.FilesSent.Single();
        Assert.Equal(("777", "quote.pdf", "application/pdf"), (sent.Recipient, sent.File.FileName, sent.File.ContentType));
        var reply = await fixture.Db.Set<ChannelMessageEntity>().SingleAsync(item => item.Author == ChannelMessageAuthor.Agent);
        Assert.Equal((ChannelMessageKind.Attachment, ChannelDeliveryStatus.Sent), (reply.Kind, reply.Delivery));
        var attachment = await fixture.Db.Set<ChannelAttachmentEntity>().SingleAsync();
        Assert.Equal((reply.Id, "quote.pdf", ChannelAttachmentStatus.Ready), (attachment.MessageId!.Value, attachment.FileName, attachment.Status));

        // A file with no words is still an answer; with nothing cited, the files the code wrote are sent.
        await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, TelegramUpdate(2, "And as a sheet?"), default);
        fixture.Files.Generated["cfile_2"] = Workbook;
        fixture.Files.Written["cntr_2"] = [new("cntr_2", "cfile_2", "quote.xlsx")];
        fixture.Responder.Next = new(null, false, null, null, ["cntr_2"]);
        await fixture.Service.RunNextAsync("test", default);
        Assert.Equal("quote.xlsx", fixture.Platform.FilesSent[^1].File.FileName);
        Assert.Single(fixture.Platform.Sent);
    }

    [Fact]
    public async Task A_person_attaches_files_to_a_reply_like_in_chat()
    {
        using var fixture = new Fixture();
        var channel = await fixture.ConnectTelegramAsync();
        await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, TelegramUpdate(1, "Price list please"), default);
        var conversation = await fixture.Db.Set<ChannelConversationEntity>().AsNoTracking().SingleAsync();

        Assert.Equal(ChannelAttachmentErrors.Invalid, (await fixture.Service.CreateAttachmentAsync(fixture.TenantId, fixture.HandlerId,
            conversation.Id, new("tool.exe", "application/octet-stream", 10), default)).Error);
        var upload = await fixture.Service.CreateAttachmentAsync(fixture.TenantId, fixture.HandlerId, conversation.Id,
            new("price-list.pdf", "application/pdf", Pdf.Length), default);
        Assert.True(upload.IsSuccess, upload.Error?.Message);
        Assert.StartsWith("https://upload.example/", upload.Value!.UploadUrl);
        var pending = await fixture.Db.Set<ChannelAttachmentEntity>().AsNoTracking().SingleAsync();
        Assert.Equal((ChannelAttachmentStatus.Pending, fixture.HandlerId), (pending.Status, pending.UploadedByUserId!.Value));

        // Not uploaded yet: refused; uploaded: verified and ready.
        Assert.Equal(ChannelAttachmentErrors.Invalid,
            (await fixture.Service.VerifyAttachmentAsync(fixture.TenantId, fixture.HandlerId, conversation.Id, pending.Id, default)).Error);
        fixture.Files.Uploads[pending.FileId!.Value] = Pdf;
        var verified = await fixture.Service.VerifyAttachmentAsync(fixture.TenantId, fixture.HandlerId, conversation.Id, pending.Id, default);
        Assert.Equal("Ready", verified.Value!.Status);
        // Only its uploader sends it.
        Assert.Equal(ChannelAttachmentErrors.NotFound, (await fixture.Service.ReplyAsync(fixture.TenantId, fixture.OwnerId, conversation.Id,
            new(null, [pending.Id]), default)).Error);
        Assert.Equal(ChannelAttachmentErrors.TooMany, (await fixture.Service.ReplyAsync(fixture.TenantId, fixture.HandlerId, conversation.Id,
            new(null, [.. Enumerable.Range(0, 6).Select(_ => Guid.NewGuid())]), default)).Error);

        var replied = await fixture.Service.ReplyAsync(fixture.TenantId, fixture.HandlerId, conversation.Id, new(null, [pending.Id]), default);
        Assert.True(replied.IsSuccess, replied.Error?.Message);
        Assert.Empty(fixture.Platform.Sent);
        Assert.Equal(("price-list.pdf", Pdf), (fixture.Platform.FilesSent.Single().File.FileName, fixture.Platform.FilesSent.Single().File.Bytes));
        var staffMessage = replied.Value!.Messages.Single(item => item.Author == "Staff");
        Assert.Equal(("Attachment", "price-list.pdf"), (staffMessage.Kind, staffMessage.Attachments!.Single().FileName));
        Assert.Equal("Human", replied.Value.Conversation.Status);
        // Sent files cannot be removed or sent again.
        Assert.Equal(ChannelAttachmentErrors.NotFound,
            (await fixture.Service.DeleteAttachmentAsync(fixture.TenantId, fixture.HandlerId, conversation.Id, pending.Id, default)).Error);
        Assert.Equal(ChannelAttachmentErrors.NotFound, (await fixture.Service.ReplyAsync(fixture.TenantId, fixture.HandlerId,
            conversation.Id, new(null, [pending.Id]), default)).Error);

        // An upload that is not sent is removed with its file.
        var unsent = await fixture.Service.CreateAttachmentAsync(fixture.TenantId, fixture.HandlerId, conversation.Id,
            new("map.png", "image/png", Png.Length), default);
        var unsentFile = (await fixture.Db.Set<ChannelAttachmentEntity>().AsNoTracking().SingleAsync(item => item.Id == unsent.Value!.Id)).FileId!.Value;
        Assert.True((await fixture.Service.DeleteAttachmentAsync(fixture.TenantId, fixture.HandlerId, conversation.Id, unsent.Value!.Id,
            default)).IsSuccess);
        Assert.Contains(unsentFile, fixture.Files.Released);
        Assert.Equal(1, await fixture.Db.Set<ChannelAttachmentEntity>().CountAsync());
    }

    [Fact]
    public async Task Deleting_a_channel_releases_its_files()
    {
        using var fixture = new Fixture();
        var channel = await fixture.ConnectTelegramAsync();
        fixture.Platform.Downloads["photo"] = Png;
        await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret,
            TelegramMedia(1, new { photo = new[] { new { file_id = "photo", file_size = 16 } } }), default);
        var fileId = (await fixture.Db.Set<ChannelAttachmentEntity>().SingleAsync()).FileId!.Value;

        Assert.True((await fixture.Service.DeleteAsync(fixture.TenantId, fixture.AgentId, channel.Id, default)).IsSuccess);
        Assert.Equal([fileId], fixture.Files.Released);
        Assert.Empty(await fixture.Db.Set<ChannelAttachmentEntity>().ToListAsync());
    }

    [Fact]
    public void A_file_is_kept_with_the_name_and_type_chat_would_give_it()
    {
        Assert.Equal("image/jpeg", ChannelAttachmentRules.ContentTypeFor("", [0xff, 0xd8, 0xff, 0xe0], photo: true));
        Assert.Null(ChannelAttachmentRules.ContentTypeFor("", Gif, photo: true));
        Assert.Equal("application/pdf", ChannelAttachmentRules.ContentTypeFor("scan", Pdf, photo: false));
        Assert.Equal(ChatAttachmentContentTypes.Excel, ChannelAttachmentRules.ContentTypeFor("prices.xlsx", Workbook, photo: false));
        Assert.Null(ChannelAttachmentRules.ContentTypeFor("setup.exe", [0x4d, 0x5a], photo: false));
        Assert.Equal("photo.jpg", ChannelAttachmentRules.NameFor(null, "image/jpeg"));
        Assert.Equal("scan.pdf", ChannelAttachmentRules.NameFor("scan", "application/pdf"));
        Assert.Equal("report.pdf", ChannelAttachmentRules.NameFor("../../report.pdf", "application/pdf"));
        Assert.Equal("[photo \"a'b.png\", attached]",
            ChannelAgentResponder.Describe(new("a\"b.png", "image/png", ChannelFileUse.Attached)));
        Assert.Equal("[file \"notes.docx\", you cannot open it]",
            ChannelAgentResponder.Describe(new("notes.docx", "application/msword", ChannelFileUse.Unreadable)));
    }

    private static string TelegramMedia(int messageId, object media)
    {
        var message = new Dictionary<string, object>
        {
            ["message_id"] = messageId,
            ["from"] = new { id = 777, first_name = "Lan" },
            ["chat"] = new { id = 777, type = "private" },
            ["date"] = 1
        };
        foreach (var property in JsonSerializer.SerializeToElement(media).EnumerateObject()) message[property.Name] = property.Value;
        return JsonSerializer.Serialize(new { update_id = messageId, message });
    }

    private static class ChatAttachmentContentTypes
    {
        public const string Excel = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    }

    /// <summary>Files in memory: what was stored, uploaded by the browser, staged, written by the agent and released.</summary>
    internal sealed class FakeChannelFiles : IChannelFileStore
    {
        public Dictionary<Guid, byte[]> Stored { get; } = [];
        public Dictionary<Guid, byte[]> Uploads { get; } = [];
        public Dictionary<string, byte[]> Generated { get; } = [];
        public Dictionary<string, IReadOnlyList<AgentChatGeneratedFile>> Written { get; } = [];
        public List<Guid> StagedFileIds { get; } = [];
        public List<Guid> Discarded { get; } = [];
        public List<Guid> Released { get; } = [];
        public List<string> ReleasedProviderFiles { get; } = [];

        public Task<FileEntity> StoreAsync(Guid tenantId, Guid userId, string fileName, string contentType, byte[] bytes,
            CancellationToken cancellationToken)
        {
            var file = File(tenantId, userId, fileName, contentType, bytes.LongLength, FileStatus.Available);
            Stored[file.Id] = bytes;
            return Task.FromResult(file);
        }

        public Task DiscardAsync(FileEntity file, CancellationToken cancellationToken)
        {
            Discarded.Add(file.Id);
            Stored.Remove(file.Id);
            return Task.CompletedTask;
        }

        public Task<byte[]?> ReadAsync(Guid tenantId, Guid fileId, long maxBytes, CancellationToken cancellationToken) =>
            Task.FromResult(Stored.TryGetValue(fileId, out var bytes) && bytes.LongLength <= maxBytes ? bytes : null);

        public (FileEntity File, string UploadUrl) CreateUpload(Guid tenantId, Guid userId, string fileName, string contentType,
            long sizeBytes, DateTimeOffset expiresAt)
        {
            var file = File(tenantId, userId, fileName, contentType, sizeBytes, FileStatus.Pending);
            return (file, $"https://upload.example/{file.Id}");
        }

        public Task<bool> VerifyUploadAsync(FileEntity file, CancellationToken cancellationToken)
        {
            if (!Uploads.TryGetValue(file.Id, out var bytes) || bytes.LongLength != file.SizeBytes) return Task.FromResult(false);
            Stored[file.Id] = bytes;
            file.Status = FileStatus.Available;
            return Task.FromResult(true);
        }

        public ChatAttachmentLink Link(FileEntity file) =>
            new($"https://files.example/{file.Id}", file.Name, file.ContentType, DateTimeOffset.UtcNow.AddMinutes(5));

        public Task<string?> StageAsync(Guid tenantId, Guid fileId, string fileName, long maxBytes, CancellationToken cancellationToken)
        {
            StagedFileIds.Add(fileId);
            return Task.FromResult<string?>($"provider-{fileId}");
        }

        public Task<byte[]?> DownloadGeneratedAsync(string containerId, string fileId, CancellationToken cancellationToken) =>
            Task.FromResult(Generated.GetValueOrDefault(fileId));

        public Task<IReadOnlyList<AgentChatGeneratedFile>> ListWrittenAsync(string containerId, int maxFiles,
            CancellationToken cancellationToken) =>
            Task.FromResult(Written.TryGetValue(containerId, out var files) ? (IReadOnlyList<AgentChatGeneratedFile>)files.Take(maxFiles).ToArray() : []);

        public Task ReleaseAsync(IReadOnlyCollection<(Guid TenantId, Guid FileId)> files, IReadOnlyCollection<string> providerFileIds,
            CancellationToken cancellationToken)
        {
            Released.AddRange(files.Select(file => file.FileId));
            ReleasedProviderFiles.AddRange(providerFileIds);
            return Task.CompletedTask;
        }

        private static FileEntity File(Guid tenantId, Guid userId, string name, string contentType, long size, FileStatus status) => new()
        {
            TenantId = tenantId,
            UploadedByUserId = userId,
            Purpose = FilePurpose.ChannelAttachment,
            Name = name,
            ContentType = contentType,
            SizeBytes = size,
            BlobContainer = "private",
            BlobName = $"tenants/{tenantId}/files/{Guid.NewGuid()}/original",
            Status = status
        };
    }
}
