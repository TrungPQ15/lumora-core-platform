using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Fixture = Lumora.Core.Tests.AgentGroupTests.Fixture;

namespace Lumora.Core.Tests;

public sealed class AgentGroupAttachmentTests
{
    private static readonly byte[] Png = [137, 80, 78, 71, 13, 10, 26, 10, 0];

    [Fact]
    public async Task Verified_files_are_attached_with_the_message_and_returned_by_every_message_read()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var grant = await fixture.Attachments().CreateAsync(fixture.TenantId, fixture.UserId, group.Id,
            new(" brief.pdf", "application/pdf", 8), default);
        Assert.True(grant.IsSuccess, grant.Error?.Message);
        var draft = await SingleAsync(fixture, grant.Value!.Id);
        // Phase 15: group files live at the tenant's file path; no user, group or draft segments.
        Assert.Equal($"tenants/{fixture.TenantId:D}/files/{draft.FileId:D}/original", draft.File.BlobName);
        Assert.Equal(("brief.pdf", AgentChatAttachmentStatus.Pending), (draft.FileName, draft.Status));
        fixture.Storage.Blobs[draft.File.BlobName] = ("%PDF-1.7"u8.ToArray(), "application/pdf");
        var verified = await fixture.Attachments().VerifyAsync(fixture.TenantId, fixture.UserId, group.Id, draft.Id, default);
        Assert.Equal(new ChatAttachmentResponse(draft.Id, "brief.pdf", "application/pdf", 8), verified.Value);
        var image = await VerifiedFileAsync(fixture, group.Id, "screen.png");

        var request = new SendAgentGroupMessageRequest(null, "Review these", Guid.NewGuid(), null, [draft.Id, image]);
        var sent = await fixture.Conversations().SendAsync(fixture.TenantId, fixture.UserId, group.Id, request, default);
        var replay = await fixture.Conversations().SendAsync(fixture.TenantId, fixture.UserId, group.Id, request, default);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        Assert.Equal(["brief.pdf", "screen.png"], sent.Value!.Message.Attachments.Select(file => file.FileName));
        Assert.Equal(sent.Value.Message, replay.Value!.Message with { Attachments = sent.Value.Message.Attachments });
        Assert.Equal(sent.Value.Message.Attachments, replay.Value.Message.Attachments);
        var conversationId = sent.Value.Conversation.Id;
        var listed = await fixture.Conversations().ListMessagesAsync(fixture.TenantId, fixture.UserId, group.Id,
            conversationId, null, 30, default);
        Assert.Equal(sent.Value.Message.Attachments, Assert.Single(listed.Value!.Items).Attachments);
        var state = await fixture.Conversations().GetStateAsync(fixture.TenantId, fixture.UserId, group.Id,
            conversationId, 0, default);
        Assert.Equal(sent.Value.Message.Attachments, Assert.Single(state.Value!.Messages).Attachments);
        await using (var db = fixture.NewDb())
        {
            var stored = await db.AgentGroupAttachment.OrderBy(file => file.CreatedAt).ToArrayAsync();
            Assert.All(stored, file => Assert.Equal((AgentChatAttachmentStatus.Attached, (Guid?)conversationId,
                (Guid?)sent.Value.Message.Id), (file.Status, file.ConversationId, file.MessageId)));
        }
        var download = await fixture.Attachments().DownloadAsync(fixture.TenantId, fixture.UserId, group.Id, image, default);
        Assert.Equal((Png, "screen.png", "image/png"), (download.Value!.Bytes, download.Value.FileName, download.Value.ContentType));
        var foreign = await fixture.Attachments().DownloadAsync(fixture.TenantId, Guid.NewGuid(), group.Id, image, default);
        Assert.Equal(AgentGroupErrors.NotFound, foreign.Error);

        // The browser reads the file through a read-only link that expires after five minutes.
        var before = DateTimeOffset.UtcNow;
        var link = await fixture.Attachments().LinkAsync(fixture.TenantId, fixture.UserId, group.Id, image, default);
        Assert.True(link.IsSuccess, link.Error?.Message);
        Assert.Equal(("screen.png", "image/png"), (link.Value!.FileName, link.Value.ContentType));
        Assert.Contains("sp=r", link.Value.Url);
        Assert.InRange(link.Value.ExpiresAt, before.AddMinutes(5), DateTimeOffset.UtcNow.AddMinutes(5));
        Assert.Equal(AgentGroupErrors.NotFound,
            (await fixture.Attachments().LinkAsync(fixture.TenantId, Guid.NewGuid(), group.Id, image, default)).Error);
        // A blob changed after it was verified gets no link.
        await using (var db = fixture.NewDb())
        {
            var stored = await db.AgentGroupAttachment.Include(file => file.File).SingleAsync(file => file.Id == image);
            stored.File.ETag = "another";
            await db.SaveChangesAsync();
        }
        Assert.Equal(AgentChatErrors.AttachmentNotFound,
            (await fixture.Attachments().LinkAsync(fixture.TenantId, fixture.UserId, group.Id, image, default)).Error);
        var plain = await fixture.SendAsync(group.Id, "No files", conversationId: conversationId);
        Assert.Empty(plain.Message.Attachments);
    }

    [Fact]
    public async Task Create_and_verify_reuse_direct_chat_rules_and_require_an_owned_active_conversation()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Hello");
        var attachments = fixture.Attachments();

        var tooLarge = await attachments.CreateAsync(fixture.TenantId, fixture.UserId, group.Id,
            new("photo.png", "image/png", ChatAttachmentRules.ImageLimit + 1), default);
        var wrongExtension = await attachments.CreateAsync(fixture.TenantId, fixture.UserId, group.Id,
            new("photo.pdf", "image/png", 10), default);
        var foreignGroup = await attachments.CreateAsync(fixture.TenantId, Guid.NewGuid(), group.Id,
            new("notes.md", "text/markdown", 10), default);
        var missingConversation = await attachments.CreateAsync(fixture.TenantId, fixture.UserId, group.Id,
            new("notes.md", "text/markdown", 10, Guid.NewGuid()), default);
        await fixture.Conversations().UpdateConversationAsync(fixture.TenantId, fixture.UserId, group.Id,
            sent.Conversation.Id, new("Archived", AgentChatSessionStatus.Archived), default);
        var archived = await attachments.CreateAsync(fixture.TenantId, fixture.UserId, group.Id,
            new("notes.md", "text/markdown", 10, sent.Conversation.Id), default);

        Assert.Equal(AgentChatErrors.InvalidAttachment, tooLarge.Error);
        Assert.Equal(AgentChatErrors.InvalidAttachment, wrongExtension.Error);
        Assert.Equal(AgentGroupErrors.NotFound, foreignGroup.Error);
        Assert.Equal(AgentGroupErrors.ConversationNotFound, missingConversation.Error);
        Assert.Equal(AgentGroupErrors.ConversationReadOnly, archived.Error);
        var spoofed = await fixture.Attachments().CreateAsync(fixture.TenantId, fixture.UserId, group.Id,
            new("photo.png", "image/png", 5), default);
        var blob = (await SingleAsync(fixture, spoofed.Value!.Id)).File.BlobName;
        fixture.Storage.Blobs[blob] = ("%PDF-"u8.ToArray(), "image/png");
        var rejected = await fixture.Attachments().VerifyAsync(fixture.TenantId, fixture.UserId, group.Id, spoofed.Value.Id, default);
        Assert.Equal(AgentChatErrors.InvalidAttachment, rejected.Error);
        Assert.Equal(AgentChatAttachmentStatus.Pending, (await SingleAsync(fixture, spoofed.Value.Id)).Status);
        var unknown = await fixture.Attachments().VerifyAsync(fixture.TenantId, fixture.UserId, group.Id, Guid.NewGuid(), default);
        Assert.Equal(AgentChatErrors.AttachmentNotFound, unknown.Error);
    }

    [Fact]
    public async Task Send_rejects_foreign_used_unverified_and_too_many_files_without_saving_the_message()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var other = await fixture.CreateGroupAsync("Other team", [fixture.Pm, fixture.Qa]);
        var first = await VerifiedFileAsync(fixture, group.Id);
        var sent = await fixture.TrySendAsync(group.Id, "First", true, attachmentIds: [first]);
        var conversationId = sent.Value!.Conversation.Id;
        var otherGroup = await VerifiedFileAsync(fixture, other.Id);
        var pending = await fixture.Attachments().CreateAsync(fixture.TenantId, fixture.UserId, group.Id,
            new("draft.pdf", "application/pdf", 8), default);
        var foreignUser = await VerifiedFileAsync(fixture, group.Id);
        await UpdateAsync(fixture, foreignUser, file => file.UserId = Guid.NewGuid());
        var boundElsewhere = await VerifiedFileAsync(fixture, group.Id);
        await UpdateAsync(fixture, boundElsewhere, file => file.ConversationId = Guid.NewGuid());
        var five = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();

        Result<SendAgentGroupMessageResponse>[] failures =
        [
            await fixture.TrySendAsync(group.Id, "Reuse", false, conversationId, attachmentIds: [first]),
            await fixture.TrySendAsync(group.Id, "Cross group", false, conversationId, attachmentIds: [otherGroup]),
            await fixture.TrySendAsync(group.Id, "Unverified", false, conversationId, attachmentIds: [pending.Value!.Id]),
            await fixture.TrySendAsync(group.Id, "Foreign", false, conversationId, attachmentIds: [foreignUser]),
            await fixture.TrySendAsync(group.Id, "Elsewhere", false, conversationId, attachmentIds: [boundElsewhere]),
            await fixture.TrySendAsync(group.Id, "Unknown", false, attachmentIds: [Guid.NewGuid()])
        ];
        var tooMany = await fixture.TrySendAsync(group.Id, "Too many", false, attachmentIds: five);
        var duplicate = await fixture.TrySendAsync(group.Id, "Twice", false, attachmentIds: [first, first]);

        Assert.All(failures, failure => Assert.Equal(AgentChatErrors.InvalidAttachment, failure.Error));
        Assert.Equal(ErrorType.Validation, tooMany.Error!.Type);
        Assert.Equal(ErrorType.Validation, duplicate.Error!.Type);
        await using var db = fixture.NewDb();
        Assert.Equal(1, await db.AgentGroupMessage.CountAsync());
        Assert.Equal(1, await db.AgentGroupConversation.CountAsync());
        Assert.Equal(1, await db.AgentGroupAttachment.CountAsync(file => file.Status == AgentChatAttachmentStatus.Attached));
        var bound = await VerifiedFileAsync(fixture, group.Id, conversationId: conversationId);
        var accepted = await fixture.TrySendAsync(group.Id, "Bound", true, conversationId, attachmentIds: [bound]);
        Assert.Equal(bound, Assert.Single(accepted.Value!.Message.Attachments).Id);
    }

    [Fact]
    public async Task Delete_removes_only_unsent_drafts_and_cleans_their_blobs()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var draft = await VerifiedFileAsync(fixture, group.Id);
        var attached = await VerifiedFileAsync(fixture, group.Id);
        await fixture.TrySendAsync(group.Id, "Sent", true, attachmentIds: [attached]);
        var draftBlob = (await SingleAsync(fixture, draft)).File.BlobName;

        var deleted = await fixture.Attachments().DeleteAsync(fixture.TenantId, fixture.UserId, group.Id, draft, default);
        var again = await fixture.Attachments().DeleteAsync(fixture.TenantId, fixture.UserId, group.Id, draft, default);
        var sent = await fixture.Attachments().DeleteAsync(fixture.TenantId, fixture.UserId, group.Id, attached, default);
        var foreign = await fixture.Attachments().DeleteAsync(fixture.TenantId, Guid.NewGuid(), group.Id, attached, default);
        var download = await fixture.Attachments().DownloadAsync(fixture.TenantId, fixture.UserId, group.Id, draft, default);

        Assert.True(deleted.IsSuccess);
        Assert.Equal(AgentChatErrors.AttachmentNotFound, again.Error);
        Assert.Equal(AgentChatErrors.AttachmentNotFound, sent.Error);
        Assert.Equal(AgentGroupErrors.NotFound, foreign.Error);
        Assert.Equal(AgentChatErrors.AttachmentNotFound, download.Error);
        Assert.Equal([draftBlob], fixture.Storage.Deleted);
        var removed = await SingleAsync(fixture, draft);
        Assert.Equal((AgentChatAttachmentStatus.Deleted, 1), (removed.Status, removed.CleanupAttempts));
        Assert.NotNull(removed.DeletedAt);
        Assert.True(removed.CleanupPending, "An unexpired upload grant keeps cleanup pending.");
        Assert.Equal(AgentChatAttachmentStatus.Attached, (await SingleAsync(fixture, attached)).Status);
    }

    [Fact]
    public async Task Conversation_and_group_deletion_mark_files_deleted_and_remove_blobs()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var first = await VerifiedFileAsync(fixture, group.Id);
        var second = await VerifiedFileAsync(fixture, group.Id);
        var third = await VerifiedFileAsync(fixture, group.Id);
        var one = await fixture.TrySendAsync(group.Id, "One", true, attachmentIds: [first]);
        await fixture.TrySendAsync(group.Id, "Two", true, attachmentIds: [second]);
        await fixture.TrySendAsync(group.Id, "Three", true, attachmentIds: [third]);
        var draft = await VerifiedFileAsync(fixture, group.Id);
        var blobs = await BlobsAsync(fixture, first, second, third, draft);

        await fixture.Conversations().DeleteConversationAsync(fixture.TenantId, fixture.UserId, group.Id,
            one.Value!.Conversation.Id, default);

        Assert.Equal([blobs[0]], fixture.Storage.Deleted);
        Assert.Equal(AgentChatAttachmentStatus.Deleted, (await SingleAsync(fixture, first)).Status);
        var download = await fixture.Attachments().DownloadAsync(fixture.TenantId, fixture.UserId, group.Id, first, default);
        Assert.Equal(AgentChatErrors.AttachmentNotFound, download.Error);

        fixture.Storage.FailCleanup = true;
        await fixture.Conversations().DeleteAllConversationsAsync(fixture.TenantId, fixture.UserId, group.Id, default);
        var pending = await SingleAsync(fixture, second);
        Assert.Equal((AgentChatAttachmentStatus.Deleted, true, 1), (pending.Status, pending.CleanupPending, pending.CleanupAttempts));
        Assert.Equal(AgentChatAttachmentStatus.Verified, (await SingleAsync(fixture, draft)).Status);

        fixture.Storage.FailCleanup = false;
        Assert.True((await fixture.Groups().DeleteAsync(fixture.TenantId, fixture.UserId, group.Id, default)).IsSuccess);

        Assert.Equal(blobs.ToHashSet(), fixture.Storage.Deleted.ToHashSet());
        Assert.Empty(fixture.Storage.Blobs);
        await using var db = fixture.NewDb();
        var files = await db.AgentGroupAttachment.IgnoreQueryFilters().ToArrayAsync();
        Assert.All(files, file => Assert.Equal(AgentChatAttachmentStatus.Deleted, file.Status));
        Assert.Equal(2, files.Single(file => file.Id == second).CleanupAttempts);
    }

    [Fact]
    public async Task New_upload_cleans_abandoned_drafts_of_the_same_group()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var other = await fixture.CreateGroupAsync("Other team", [fixture.Pm, fixture.Qa]);
        var abandoned = await VerifiedFileAsync(fixture, group.Id);
        var recent = await VerifiedFileAsync(fixture, group.Id);
        var otherGroup = await VerifiedFileAsync(fixture, other.Id);
        foreach (var id in new[] { abandoned, otherGroup })
            await UpdateAsync(fixture, id, file => file.UploadExpiresAt = DateTime.UtcNow.AddHours(-2));
        var abandonedBlob = (await SingleAsync(fixture, abandoned)).File.BlobName;

        var created = await fixture.Attachments().CreateAsync(fixture.TenantId, fixture.UserId, group.Id,
            new("next.pdf", "application/pdf", 8), default);

        Assert.True(created.IsSuccess);
        Assert.Equal([abandonedBlob], fixture.Storage.Deleted);
        var cleaned = await SingleAsync(fixture, abandoned);
        Assert.Equal((AgentChatAttachmentStatus.Deleted, false), (cleaned.Status, cleaned.CleanupPending));
        Assert.Equal(AgentChatAttachmentStatus.Verified, (await SingleAsync(fixture, recent)).Status);
        Assert.Equal(AgentChatAttachmentStatus.Verified, (await SingleAsync(fixture, otherGroup)).Status);
    }

    [Fact]
    public async Task Agents_receive_the_newest_unseen_user_files_and_the_transcript_names_them()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var first = new[]
        {
            await VerifiedFileAsync(fixture, group.Id, "a.pdf"), await VerifiedFileAsync(fixture, group.Id, "b.png"),
            await VerifiedFileAsync(fixture, group.Id, "c.pdf")
        };
        var sent = await fixture.TrySendAsync(group.Id, "Review these", true, target: fixture.Dev.Id, attachmentIds: first);
        fixture.Provider.Reply("Reviewed.");
        await fixture.ProcessAsync(sent.Value!.Run!.Id);
        var conversationId = sent.Value.Conversation.Id;
        var second = new[]
        {
            await VerifiedFileAsync(fixture, group.Id, "d.pdf", conversationId),
            await VerifiedFileAsync(fixture, group.Id, "e.png")
        };
        var next = await fixture.TrySendAsync(group.Id, "Test these", true, conversationId, fixture.Qa.Id, second);
        fixture.Storage.Unreadable.Add((await SingleAsync(fixture, second[0])).File.BlobName);
        fixture.Provider.Reply("Tested.");
        await fixture.ProcessAsync(next.Value!.Run!.Id);
        var third = await fixture.TrySendAsync(group.Id, "Thanks", true, conversationId, fixture.Dev.Id);
        fixture.Provider.Reply("You are welcome.");
        await fixture.ProcessAsync(third.Value!.Run!.Id);

        var requests = fixture.Provider.Requests;
        Assert.Equal(["a.pdf", "b.png", "c.pdf"], requests[0].Attachments!.Select(file => file.FileName));
        Assert.Equal(Png, requests[0].Attachments![1].Bytes);
        Assert.Contains("Review these [Attachments: a.pdf, b.png, c.pdf]", requests[0].Message);
        // The newest five unseen files (d.pdf cannot be read).
        Assert.Equal(["a.pdf", "b.png", "c.pdf", "e.png"], requests[1].Attachments!.Select(file => file.FileName));
        Assert.Contains("[Attachments: a.pdf, b.png, c.pdf]", requests[1].Message);
        Assert.Contains("Test these [Attachments: d.pdf, e.png]", requests[1].Message);
        Assert.Equal(["e.png"], requests[2].Attachments!.Select(file => file.FileName));
        Assert.Contains("[Attachments: d.pdf, e.png]", requests[2].Message);
        Assert.DoesNotContain("a.pdf", requests[2].Message);
        await using var db = fixture.NewDb();
        Assert.All(await db.AgentGroupRun.ToArrayAsync(), run => Assert.Equal(AgentGroupRunStatus.Completed, run.Status));
    }

    [Fact]
    public void Transcript_names_files_only_on_user_lines()
    {
        var agentId = Guid.NewGuid();
        AgentGroupMessageEntity[] messages =
        [
            new()
            {
                Sequence = 1, Sender = AgentGroupMessageSender.User, Content = "See files",
                Attachments =
                [
                    new() { FileName = "a.pdf", CreatedAt = new DateTime(2026, 1, 1) },
                    new() { FileName = "gone.png", CreatedAt = new DateTime(2026, 1, 2), DeletedAt = DateTime.UtcNow },
                    new() { FileName = "b.png", CreatedAt = new DateTime(2026, 1, 3) }
                ]
            },
            new()
            {
                Sequence = 2, Sender = AgentGroupMessageSender.Agent, AgentId = agentId, Content = "Done",
                Attachments = [new() { FileName = "agent.pdf" }]
            }
        ];

        var transcript = AgentGroupPrompts.Transcript(messages, Guid.NewGuid(), 0, 0, agentId,
            new Dictionary<Guid, string> { [agentId] = "PM" });

        Assert.Contains("See files [Attachments: a.pdf, b.png]", transcript.Text);
        Assert.DoesNotContain("gone.png", transcript.Text);
        Assert.DoesNotContain("agent.pdf", transcript.Text);
    }

    private static async Task<Guid> VerifiedFileAsync(Fixture fixture, Guid groupId, string fileName = "brief.pdf",
        Guid? conversationId = null)
    {
        var (type, bytes) = fileName.EndsWith(".png", StringComparison.Ordinal)
            ? ("image/png", Png)
            : ("application/pdf", "%PDF-1.7"u8.ToArray());
        var grant = await fixture.Attachments().CreateAsync(fixture.TenantId, fixture.UserId, groupId,
            new(fileName, type, bytes.Length, conversationId), default);
        Assert.True(grant.IsSuccess, grant.Error?.Message);
        fixture.Storage.Blobs[(await SingleAsync(fixture, grant.Value!.Id)).File.BlobName] = (bytes, type);
        var verified = await fixture.Attachments().VerifyAsync(fixture.TenantId, fixture.UserId, groupId,
            grant.Value.Id, default);
        Assert.True(verified.IsSuccess, verified.Error?.Message);
        // Distinct timestamps keep the per-message file order deterministic.
        await Task.Delay(2);
        return grant.Value.Id;
    }

    private static async Task<AgentGroupAttachmentEntity> SingleAsync(Fixture fixture, Guid id)
    {
        await using var db = fixture.NewDb();
        return await db.AgentGroupAttachment.IgnoreQueryFilters().AsNoTracking().Include(file => file.File).SingleAsync(file => file.Id == id);
    }

    private static async Task UpdateAsync(Fixture fixture, Guid id, Action<AgentGroupAttachmentEntity> update)
    {
        await using var db = fixture.NewDb();
        update(await db.AgentGroupAttachment.SingleAsync(file => file.Id == id));
        await db.SaveChangesAsync();
    }

    private static async Task<string[]> BlobsAsync(Fixture fixture, params Guid[] ids)
    {
        var blobs = new List<string>();
        foreach (var id in ids) blobs.Add((await SingleAsync(fixture, id)).File.BlobName);
        return [.. blobs];
    }
}
