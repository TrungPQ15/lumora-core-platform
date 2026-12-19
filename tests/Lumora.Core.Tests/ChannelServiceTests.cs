using System.Security.Cryptography;
using System.Text;
using Lumora.Core.Application.Features.Channels;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Features.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>2026-12-07: an agent answers customers on Telegram and Messenger, and hands them to a person when needed.</summary>
public sealed partial class ChannelServiceTests
{
    private const string BotToken = "123456789:AAEbikeRentalTestTokenValue_123";
    private const string AppSecret = "messenger-app-secret";

    [Fact]
    public async Task A_bot_is_connected_once_with_its_token_protected_and_its_webhook_registered()
    {
        using var fixture = new Fixture();
        var result = await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId,
            new("telegram", BotToken, null), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal("@bike_rental_bot", result.Value!.Name);
        var stored = await fixture.Db.Set<AgentChannelEntity>().SingleAsync();
        Assert.Equal("p:" + BotToken, stored.ProtectedToken);
        var registration = Assert.Single(fixture.Platform.Registrations);
        Assert.Equal($"https://api.bikerental.example/api/channels/telegram/{stored.Id}", registration.Url);
        Assert.Equal(stored.WebhookSecret, registration.Secret);

        var again = await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId,
            new("Telegram", BotToken, null), default);
        Assert.Equal(ChannelErrors.AlreadyConnected, again.Error);
        Assert.Equal(ChannelErrors.InvalidKind,
            (await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId, new("zalo", BotToken, null), default)).Error);
        fixture.Platform.Accept = false;
        Assert.Equal(ChannelErrors.TokenRejected,
            (await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId, new("telegram", "1:bad", null), default)).Error);
    }

    [Fact]
    public async Task Messenger_needs_the_app_settings_and_a_public_address()
    {
        using var fixture = new Fixture(messenger: false);
        Assert.Equal(ChannelErrors.NotConfigured, (await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId,
            new("messenger", "page-token", "1234567890"), default)).Error);
        using var noAddress = new Fixture(publicUrl: null);
        Assert.Equal(ChannelErrors.NotConfigured, (await noAddress.Service.ConnectAsync(noAddress.TenantId, noAddress.OwnerId,
            noAddress.AgentId, new("telegram", BotToken, null), default)).Error);
        Assert.False((await noAddress.Service.GetSetupAsync(default)).Value!.TelegramAvailable);
    }

    [Fact]
    public async Task A_telegram_message_is_stored_once_and_answered_by_the_agent()
    {
        using var fixture = new Fixture();
        var channel = await fixture.ConnectTelegramAsync();

        Assert.False(await fixture.Service.HandleTelegramAsync(channel.Id, "wrong", TelegramUpdate(1, "Hi"), default));
        Assert.True(await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, TelegramUpdate(1, "Do you rent e-bikes?"), default));
        Assert.True(await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, TelegramUpdate(1, "Do you rent e-bikes?"), default));
        Assert.True(await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, TelegramUpdate(2, "Hi all", group: true), default));
        var conversation = await fixture.Db.Set<ChannelConversationEntity>().SingleAsync();
        Assert.Equal("Lan Rider", conversation.DisplayName);
        var listed = (await fixture.Service.ListAsync(fixture.TenantId, new ChannelInboxQuery { Status = "agent" }, default)).Value!.Items.Single();
        Assert.Equal(("Lan Rider", "777", "Text"), (listed.DisplayName, listed.CustomerRef, listed.LastMessageKind));
        Assert.NotNull(conversation.ReplyRequestedAt);
        Assert.Single(await fixture.Db.Set<ChannelMessageEntity>().ToListAsync());

        fixture.Responder.Next = new("Yes, from 150,000 VND a day.", false, null);
        Assert.True(await fixture.Service.RunNextAsync("test", default));
        Assert.False(await fixture.Service.RunNextAsync("test", default));

        var sent = Assert.Single(fixture.Platform.Sent);
        Assert.Equal(("777", "Yes, from 150,000 VND a day."), (sent.Recipient, sent.Text));
        Assert.Equal("Do you rent e-bikes?", Assert.Single(fixture.Responder.Seen!.Transcript).Text);
        Assert.Equal(fixture.OwnerId, fixture.Responder.Seen.OwnerUserId);
        conversation = await fixture.Db.Set<ChannelConversationEntity>().AsNoTracking().SingleAsync();
        Assert.Null(conversation.ReplyRequestedAt);
        Assert.Equal(ChannelConversationStatus.Agent, conversation.Status);
        var reply = await fixture.Db.Set<ChannelMessageEntity>().SingleAsync(message => message.Author == ChannelMessageAuthor.Agent);
        Assert.Equal(ChannelDeliveryStatus.Sent, reply.Delivery);
    }

    [Fact]
    public async Task A_handoff_stops_the_agent_tells_the_handlers_and_a_person_answers()
    {
        using var fixture = new Fixture();
        var channel = await fixture.ConnectTelegramAsync();
        await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, TelegramUpdate(1, "My bike broke down on the road"), default);
        fixture.Responder.Next = new("A colleague will reply soon.", true, ChannelHandoffReasons.AgentAsked);
        await fixture.Service.RunNextAsync("test", default);

        var conversation = await fixture.Db.Set<ChannelConversationEntity>().AsNoTracking().SingleAsync();
        Assert.Equal(ChannelConversationStatus.Human, conversation.Status);
        Assert.True(conversation.NeedsReply);
        var notification = Assert.Single(await fixture.Db.Set<NotificationEntity>().ToListAsync());
        Assert.Equal(fixture.HandlerId, notification.UserId);
        Assert.Contains("customerHandoff", notification.Metadata!.RootElement.ToString());

        // While a person handles it, the agent stays silent and the handlers are told once.
        await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, TelegramUpdate(2, "Hello?"), default);
        Assert.False(await fixture.Service.RunNextAsync("test", default));
        Assert.Single(await fixture.Db.Set<NotificationEntity>().ToListAsync());

        var answered = await fixture.Service.ReplyAsync(fixture.TenantId, fixture.HandlerId, conversation.Id, new("I'm on my way."), default);
        Assert.True(answered.IsSuccess);
        Assert.False(answered.Value!.Conversation.NeedsReply);
        Assert.Equal(fixture.HandlerId, answered.Value.Conversation.AssigneeUserId);
        Assert.Equal("I'm on my way.", fixture.Platform.Sent[^1].Text);

        await fixture.Service.ReturnToAgentAsync(fixture.TenantId, fixture.HandlerId, conversation.Id, default);
        await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, TelegramUpdate(3, "Thanks!"), default);
        fixture.Responder.Next = new("You're welcome!", false, null);
        Assert.True(await fixture.Service.RunNextAsync("test", default));
        Assert.Equal("You're welcome!", fixture.Platform.Sent[^1].Text);
    }

    // 2026-12-07: no keyword list; the agent understands "cho mình gặp nhân viên" and hands over itself.
    [Fact]
    public async Task Asking_for_a_person_is_understood_by_the_agent()
    {
        using var fixture = new Fixture();
        var channel = await fixture.ConnectTelegramAsync();
        await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, TelegramUpdate(1, "Cho mình gặp nhân viên với"), default);
        fixture.Responder.Next = ChannelAgentResponder.Parse("Dạ, nhân viên sẽ trả lời bạn ngay ạ. [[HANDOFF]]");
        await fixture.Service.RunNextAsync("test", default);

        Assert.Equal("Cho mình gặp nhân viên với", fixture.Responder.Seen!.Transcript[^1].Text);
        Assert.Equal("Dạ, nhân viên sẽ trả lời bạn ngay ạ.", fixture.Platform.Sent.Single().Text);
        var handedOff = await fixture.Db.Set<ChannelConversationEntity>().SingleAsync();
        Assert.Equal((ChannelConversationStatus.Human, ChannelHandoffReasons.AgentAsked), (handedOff.Status, handedOff.HandoffReason));
    }

    // 2026-12-07: a photo is stored as an attachment (its caption as text), never as a magic string.
    [Fact]
    public async Task A_photo_is_an_attachment_the_agent_is_told_about()
    {
        using var fixture = new Fixture();
        var channel = await fixture.ConnectTelegramAsync();
        var photo = System.Text.Json.JsonSerializer.Serialize(new
        {
            update_id = 5,
            message = new
            {
                message_id = 5,
                from = new { id = 777, first_name = "Lan" },
                chat = new { id = 777, type = "private" },
                date = 1,
                photo = new[] { new { file_id = "abc", width = 90, height = 90 } },
                caption = "The chain is broken"
            }
        });
        await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, photo, default);
        var message = await fixture.Db.Set<ChannelMessageEntity>().SingleAsync();
        Assert.Equal((ChannelMessageKind.Attachment, "The chain is broken"), (message.Kind, message.Text));
        Assert.Equal(ChannelMessageKind.Attachment, (await fixture.Db.Set<ChannelConversationEntity>().SingleAsync()).LastMessageKind);

        await fixture.Service.RunNextAsync("test", default);
        var line = Assert.Single(fixture.Responder.Seen!.Transcript);
        var text = ChannelAgentResponder.TranscriptMessage(fixture.Responder.Seen);
        Assert.Equal(ChannelMessageKind.Attachment, line.Kind);
        // 2026-12-19: the photo could not be downloaded here, so it is kept as "not kept" and the agent is told so.
        Assert.Equal(ChannelFileUse.NotKept, Assert.Single(line.Files!).Use);
        Assert.Contains("Customer: [\"photo\", you cannot see it] The chain is broken", text);
        // Messages from before files were kept still read as an attachment the agent cannot see.
        var legacy = ChannelAgentResponder.TranscriptMessage(fixture.Responder.Seen with
        {
            Transcript = [new(ChannelMessageAuthor.Customer, "The chain is broken", ChannelMessageKind.Attachment)]
        });
        Assert.Contains($"Customer: {ChannelAgentResponder.AttachmentForAgent} The chain is broken", legacy);
    }

    [Fact]
    public async Task A_closed_conversation_opens_again_for_the_agent_when_the_customer_writes()
    {
        using var fixture = new Fixture();
        var channel = await fixture.ConnectTelegramAsync();
        await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, TelegramUpdate(1, "Hi"), default);
        var conversation = await fixture.Db.Set<ChannelConversationEntity>().SingleAsync();
        await fixture.Service.CloseAsync(fixture.TenantId, fixture.HandlerId, conversation.Id, default);
        Assert.False(await fixture.Service.RunNextAsync("test", default));
        await fixture.Service.HandleTelegramAsync(channel.Id, channel.WebhookSecret, TelegramUpdate(2, "Back again"), default);
        conversation = await fixture.Db.Set<ChannelConversationEntity>().AsNoTracking().SingleAsync();
        Assert.Equal(ChannelConversationStatus.Agent, conversation.Status);
        Assert.NotNull(conversation.ReplyRequestedAt);
        var page = await fixture.Service.ListAsync(fixture.TenantId, new ChannelInboxQuery { Status = "agent" }, default);
        Assert.Equal(1, page.Value!.Counts.Agent);
        Assert.Single(page.Value.Items);
    }

    [Fact]
    public async Task Messenger_events_are_signed_routed_by_page_and_echoes_are_skipped()
    {
        using var fixture = new Fixture();
        var connected = await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId,
            new("messenger", "page-token", "1234567890"), default);
        Assert.True(connected.IsSuccess, connected.Error?.Message);
        Assert.Equal("1234567890", fixture.Platform.Registrations.Single().ExternalId);
        var body = Encoding.UTF8.GetBytes("""
            {"object":"page","entry":[{"id":"1234567890","messaging":[
              {"sender":{"id":"555"},"recipient":{"id":"1234567890"},"timestamp":1,"message":{"mid":"m1","text":"Open on Sunday?"}},
              {"sender":{"id":"1234567890"},"recipient":{"id":"555"},"timestamp":2,"message":{"mid":"m2","text":"echo","is_echo":true,"metadata":"lumora"}}
            ]}]}
            """);

        Assert.False(await fixture.Service.HandleMessengerAsync("sha256=00", body, default));
        Assert.True(await fixture.Service.HandleMessengerAsync(Sign(body), body, default));
        var message = Assert.Single(await fixture.Db.Set<ChannelMessageEntity>().ToListAsync());
        Assert.Equal("Open on Sunday?", message.Text);
        var conversation = await fixture.Db.Set<ChannelConversationEntity>().SingleAsync();
        Assert.Equal("555", conversation.ExternalUserId);

        Assert.Equal("ok", fixture.Service.VerifyMessenger("subscribe", "verify-me", "ok"));
        Assert.Null(fixture.Service.VerifyMessenger("subscribe", "wrong", "ok"));
    }

    // 2026-12-07: someone answers from the Page inbox (Meta Business Suite), outside Lumora.
    [Fact]
    public async Task A_reply_sent_from_the_page_joins_the_history_and_silences_the_agent()
    {
        using var fixture = new Fixture();
        await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId,
            new("messenger", "page-token", "1234567890"), default);
        var question = Encoding.UTF8.GetBytes("""
            {"object":"page","entry":[{"id":"1234567890","messaging":[
              {"sender":{"id":"555"},"recipient":{"id":"1234567890"},"timestamp":1,"message":{"mid":"m1","text":"Is the shop open?"}}]}]}
            """);
        await fixture.Service.HandleMessengerAsync(Sign(question), question, default);
        var fromPage = Encoding.UTF8.GetBytes("""
            {"object":"page","entry":[{"id":"1234567890","messaging":[
              {"sender":{"id":"1234567890"},"recipient":{"id":"555"},"timestamp":2,"message":{"mid":"m2","text":"Yes, until 8pm!","is_echo":true,"app_id":263902037430900}}]}]}
            """);
        Assert.True(await fixture.Service.HandleMessengerAsync(Sign(fromPage), fromPage, default));
        Assert.True(await fixture.Service.HandleMessengerAsync(Sign(fromPage), fromPage, default));

        var conversation = await fixture.Db.Set<ChannelConversationEntity>().AsNoTracking().SingleAsync();
        Assert.Equal((ChannelConversationStatus.Human, ChannelHandoffReasons.PageReply), (conversation.Status, conversation.HandoffReason));
        Assert.Null(conversation.ReplyRequestedAt);
        Assert.False(conversation.NeedsReply);
        var staff = Assert.Single(await fixture.Db.Set<ChannelMessageEntity>().Where(message => message.Author == ChannelMessageAuthor.Staff)
            .ToListAsync());
        Assert.Equal("Yes, until 8pm!", staff.Text);
        Assert.False(await fixture.Service.RunNextAsync("test", default));
        Assert.Empty(fixture.Platform.Sent);
    }

    [Fact]
    public async Task A_person_cannot_answer_on_messenger_after_the_24_hour_window()
    {
        using var fixture = new Fixture();
        await fixture.Service.ConnectAsync(fixture.TenantId, fixture.OwnerId, fixture.AgentId,
            new("messenger", "page-token", "1234567890"), default);
        var body = Encoding.UTF8.GetBytes("""
            {"object":"page","entry":[{"id":"1234567890","messaging":[
              {"sender":{"id":"555"},"recipient":{"id":"1234567890"},"timestamp":1,"message":{"mid":"m1","text":"Hello"}}]}]}
            """);
        await fixture.Service.HandleMessengerAsync(Sign(body), body, default);
        var conversation = await fixture.Db.Set<ChannelConversationEntity>().SingleAsync();
        conversation.LastInboundAt = DateTime.UtcNow.AddHours(-25);
        await fixture.Db.SaveChangesAsync();

        var result = await fixture.Service.ReplyAsync(fixture.TenantId, fixture.HandlerId, conversation.Id, new("Sorry for the wait"), default);
        Assert.Equal(ChannelErrors.ReplyWindowClosed, result.Error);
        Assert.Empty(fixture.Platform.Sent);
    }

    [Theory]
    [InlineData("**Yes**, see [our prices](https://bikerental.example/prices) [S1].", "Yes, see our prices (https://bikerental.example/prices).", false)]
    [InlineData("I'll ask a colleague. [[HANDOFF]]", "I'll ask a colleague.", true)]
    [InlineData("[[handoff]]", null, true)]
    public void Agent_answers_become_plain_chat_text(string reply, string? text, bool handoff)
    {
        var parsed = ChannelAgentResponder.Parse(reply);
        Assert.Equal((text, handoff), (parsed.Text, parsed.Handoff));
    }

    [Fact]
    public void The_transcript_keeps_the_newest_messages_and_skips_notes()
    {
        var lines = Enumerable.Range(1, 30).Select(index => new ChannelTranscriptLine(
            index % 2 == 1 ? ChannelMessageAuthor.Customer : ChannelMessageAuthor.Agent, $"message {index}")).ToList();
        lines.Add(new(ChannelMessageAuthor.System, "internal note"));
        var text = ChannelAgentResponder.TranscriptMessage(new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), ChannelKind.Telegram, lines));
        Assert.DoesNotContain("message 10\n", text);
        Assert.Contains("You: message 30", text);
        Assert.DoesNotContain("internal note", text);
    }

    private static string Sign(byte[] body) =>
        "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(AppSecret), body)).ToLowerInvariant();

    private static string TelegramUpdate(int messageId, string text, bool group = false) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            update_id = messageId,
            message = new
            {
                message_id = messageId,
                from = new { id = 777, first_name = "Lan", last_name = "Rider" },
                chat = new { id = group ? -100 : 777, type = group ? "group" : "private" },
                date = 1,
                text
            }
        });

    private sealed class Fixture : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create();
        public Guid TenantId { get; } = Guid.NewGuid();
        public Guid OwnerId { get; } = Guid.NewGuid();
        public Guid HandlerId { get; } = Guid.NewGuid();
        public Guid AgentId { get; }
        public FakePlatform Platform { get; } = new();
        public FakeResponder Responder { get; } = new();
        public FakeChannelFiles Files { get; } = new();
        public ChannelService Service { get; }

        public Fixture(bool messenger = true, string? publicUrl = "https://api.bikerental.example/")
        {
            var agent = new AgentEntity { TenantId = TenantId, Name = "Rental desk" };
            AgentId = agent.Id;
            Db.Add(agent);
            Db.Add(new UserEntity { Id = HandlerId, Email = "handler@bikerental.example", FirstName = "Minh" });
            Db.SaveChanges();
            var directory = new HelpCenterTests.FakeDirectory();
            directory.Handlers.Add(new SupportPerson(HandlerId, "handler@bikerental.example", "Minh"));
            var settings = new ChannelOptions
            {
                PublicApiBaseUrl = publicUrl,
                MessengerAppSecret = messenger ? AppSecret : null,
                MessengerVerifyToken = messenger ? "verify-me" : null
            };
            Service = new ChannelService(Db, Platform, new AgentChatCommandServiceFactory.TestSecrets(), Options.Create(settings),
                Responder, directory, new Phase12Tests.NoAudit(), TimeProvider.System, NullLogger<ChannelService>.Instance, Files);
        }

        public async Task<AgentChannelEntity> ConnectTelegramAsync()
        {
            var result = await Service.ConnectAsync(TenantId, OwnerId, AgentId, new("telegram", BotToken, null), default);
            Assert.True(result.IsSuccess, result.Error?.Message);
            return await Db.Set<AgentChannelEntity>().AsNoTracking().SingleAsync();
        }

        public void Dispose() => Db.Dispose();
    }

    private sealed class FakePlatform : IChannelPlatformClient
    {
        public bool Accept { get; set; } = true;
        public List<(string ExternalId, string Url, string Secret)> Registrations { get; } = [];
        public List<(string Recipient, string Text)> Sent { get; } = [];
        /// <summary>The bytes each file source downloads to; any other source fails.</summary>
        public Dictionary<string, byte[]> Downloads { get; } = [];
        public List<ChannelInboundFile> Requested { get; } = [];
        public List<(string Recipient, ChannelOutboundFile File)> FilesSent { get; } = [];
        public bool FailFiles { get; set; }

        public Task<ChannelDownload> DownloadAsync(ChannelKind kind, string token, ChannelInboundFile file, long maxBytes,
            CancellationToken cancellationToken)
        {
            Requested.Add(file);
            return Task.FromResult(file.Source is { } source && Downloads.TryGetValue(source, out var bytes)
                ? bytes.LongLength > maxBytes ? ChannelDownload.TooLarge : new ChannelDownload(bytes, ChannelAttachmentStatus.Ready)
                : ChannelDownload.Failed);
        }

        public Task<ChannelSendResult> SendFileAsync(ChannelKind kind, string token, string externalId, string recipientId,
            ChannelOutboundFile file, CancellationToken cancellationToken)
        {
            if (FailFiles) return Task.FromResult(new ChannelSendResult(false, "HTTP 400"));
            FilesSent.Add((recipientId, file));
            return Task.FromResult(new ChannelSendResult(true));
        }

        public Task<ChannelAccount?> IdentifyAsync(ChannelKind kind, string token, string? pageId, CancellationToken cancellationToken) =>
            Task.FromResult<ChannelAccount?>(!Accept ? null
                : kind == ChannelKind.Telegram ? new("123456789", "@bike_rental_bot") : new(pageId!, "Bike Rental Page"));

        public Task<string?> RegisterAsync(ChannelKind kind, string token, string externalId, string webhookUrl, string secret,
            CancellationToken cancellationToken)
        {
            Registrations.Add((externalId, webhookUrl, secret));
            return Task.FromResult<string?>(null);
        }

        public Task UnregisterAsync(ChannelKind kind, string token, string externalId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<ChannelSendResult> SendTextAsync(ChannelKind kind, string token, string externalId, string recipientId, string text,
            CancellationToken cancellationToken)
        {
            Sent.Add((recipientId, text));
            return Task.FromResult(new ChannelSendResult(true));
        }

        public Task<string?> ExchangeFacebookCodeAsync(string code, string redirectUri, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);

        public Task<FacebookPageList?> ListFacebookPagesAsync(string userToken, int max, bool withTokens,
            CancellationToken cancellationToken) => Task.FromResult<FacebookPageList?>(null);
    }

    private sealed class FakeResponder : IChannelAgentResponder
    {
        public ChannelAgentReply Next { get; set; } = new("Hello!", false, null);
        public ChannelReplyContext? Seen { get; private set; }

        public Task<ChannelAgentReply> ReplyAsync(AgentEntity agent, ChannelReplyContext context, CancellationToken cancellationToken)
        {
            Seen = context;
            return Task.FromResult(Next);
        }
    }
}
