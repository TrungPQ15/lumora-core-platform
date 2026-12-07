using System.Reflection;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.DataLifecycle;
using Lumora.Core.Application.Features.EmailCampaigns;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Features.EmailCampaigns;
using Lumora.Core.Infrastructure.Repositories;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>Email campaigns (2026-11-28, Core docs/email-campaigns-plan.md), with the made-up bike rental workspace.</summary>
public sealed class EmailCampaignTests
{
    [Fact]
    public async Task A_workspace_writes_its_own_templates_in_Email_templates()
    {
        using var fixture = new Fixture();
        var (_, ana, _, _, _, _) = await fixture.SeedAsync();
        var permissions = new[] { Lumora.Core.Domain.Constants.Permissions.EmailTemplate.View, Lumora.Core.Domain.Constants.Permissions.EmailTemplate.Manage };
        var service = fixture.Templates(ana, permissions);

        var created = await service.CreateCustomAsync(fixture.TenantId, new("Spring newsletter"), default);
        Assert.True(created.IsSuccess, created.Error?.Message);
        var key = created.Value!.EventKey;
        Assert.StartsWith(EmailCustomTemplates.Prefix, key);
        var listed = await service.ListAsync(EmailTemplateScope.Tenant, fixture.TenantId, default);
        Assert.Equal("Spring newsletter", Assert.Single(listed, item => item.EventKey == key).Name);
        Assert.True(Assert.Single(listed, item => item.EventKey == key).Custom);
        Assert.DoesNotContain(await service.ListAsync(EmailTemplateScope.Default, fixture.TenantId, default), item => item.Custom);

        // The same editor as Lumora's emails: draft, publish, the campaign variables, unknown variables refused.
        var detail = (await service.GetAsync(EmailTemplateScope.Tenant, fixture.TenantId, key, default)).Value!;
        Assert.True(detail.Custom);
        Assert.Equal(["first_name", "recipient_name", "workspace_name"], detail.Variables.Select(variable => variable.Name));
        Assert.Contains("{{price}}", (await service.SaveDraftAsync(EmailTemplateScope.Tenant, fixture.TenantId, key, "vi",
            new("Hi", null, "<p>{{price}}</p>"), default)).Error!.Message);
        Assert.True((await service.SaveDraftAsync(EmailTemplateScope.Tenant, fixture.TenantId, key, "vi",
            new("Xe mới cho {{first_name}}", null, "<p>Chào {{first_name}}</p>"), default)).IsSuccess);
        Assert.True((await service.PublishAsync(EmailTemplateScope.Tenant, fixture.TenantId, key, "vi", default)).IsSuccess);
        Assert.Equal("Spring rides", (await service.RenameCustomAsync(fixture.TenantId, key, new("Spring rides"), default)).Value!.Name);

        var options = (await fixture.Service.ListTemplatesAsync(fixture.TenantId, default)).Value!;
        var option = Assert.Single(options, item => item.Key == key);
        Assert.Equal((key, "Spring rides", "Xe mới cho {{first_name}}"), (option.Key, option.Name, option.Subject));
        Assert.Equal(["vi"], option.PublishedLanguages);

        // Another workspace cannot open it.
        Assert.Same(EmailTemplateErrors.NotFound, (await service.GetAsync(EmailTemplateScope.Tenant, Guid.NewGuid(), key, default)).Error);
    }

    [Fact]
    public async Task A_promotion_reaches_departments_and_people_once_and_skips_who_opted_out()
    {
        using var fixture = new Fixture();
        var (sales, ana, binh, chi, dung, em) = await fixture.SeedAsync();
        // Em opted out of promotions; Dung's membership is suspended.
        await fixture.Service.SetPreferenceAsync(fixture.TenantId, em, new(false), default);

        var created = await fixture.Service.CreateAsync(fixture.TenantId, ana, fixture.Request with
        {
            Kind = EmailCampaignKind.Promotion,
            DepartmentIds = [sales],
            UserIds = [chi, binh, em]
        }, default);
        Assert.True(created.IsSuccess, created.Error?.Message);
        var campaign = created.Value!;
        Assert.Equal(EmailCampaignStatus.Draft, campaign.Status);
        Assert.Equal(["Sales"], campaign.Departments.Select(department => department.Name));

        var audience = (await fixture.Service.CountAudienceAsync(fixture.TenantId, new(false, [sales], [chi, binh, em], EmailCampaignKind.Promotion), default)).Value!;
        Assert.Equal((4, 1), (audience.Count, audience.OptedOut));

        var sent = await fixture.Service.SendAsync(fixture.TenantId, ana, campaign.Id, new(), default);
        Assert.Equal(EmailCampaignStatus.Sending, sent.Value!.Status);
        Assert.Equal((4, 1, 3), (sent.Value.Counts.Recipients, sent.Value.Counts.Skipped, sent.Value.Counts.Waiting));
        while (await fixture.Service.RunNextAsync("test", default)) { }

        var done = (await fixture.Service.GetAsync(fixture.TenantId, campaign.Id, default)).Value!;
        Assert.Equal(EmailCampaignStatus.Sent, done.Status);
        Assert.Equal((4, 3, 0, 1, 0), (done.Counts.Recipients, done.Counts.Sent, done.Counts.Failed, done.Counts.Skipped, done.Counts.Waiting));
        Assert.Equal(["ana@bikerental.example.test", "binh@bikerental.example.test", "chi@bikerental.example.test"],
            fixture.Delivery.Sent.Select(item => item.Envelope.To).Order());
        var (envelope, email) = fixture.Delivery.Sent.Single(item => item.Envelope.To == "binh@bikerental.example.test");
        Assert.Equal("Spring rides for Binh", email.Subject);
        Assert.Contains("the new bikes are in", email.Text);
        Assert.Contains("https://app.example.test/email/unsubscribe?token=", email.Html);
        Assert.Contains("Hủy nhận email quảng bá", email.Text);
        Assert.StartsWith("https://api.example.test/api/email-unsubscribe/one-click?token=", envelope.ListUnsubscribe);
        Assert.True(envelope.OneClickUnsubscribe);

        var skipped = (await fixture.Service.ListRecipientsAsync(fixture.TenantId, campaign.Id, new(EmailCampaignRecipientStatus.Skipped, null), default)).Value!;
        Assert.Equal((em, EmailCampaignReasons.OptedOut), (Assert.Single(skipped.Data).UserId, skipped.Data[0].Reason));
        // Every email is in the delivery log, as "campaign".
        Assert.Equal(3, await fixture.Db.Set<EmailDeliveryEntity>().CountAsync(row => row.EventKey == EmailCampaignService.EventKey));
        // A sent campaign can no longer change.
        Assert.Same(EmailCampaignErrors.NotEditable, (await fixture.Service.UpdateAsync(fixture.TenantId, ana, campaign.Id, fixture.Request, default)).Error);
    }

    [Fact]
    public async Task An_announcement_goes_to_everyone_and_to_the_bell_without_an_unsubscribe_link()
    {
        using var fixture = new Fixture();
        var (_, ana, _, _, _, em) = await fixture.SeedAsync();
        await fixture.Service.SetPreferenceAsync(fixture.TenantId, em, new(false), default);
        var campaign = (await fixture.Service.CreateAsync(fixture.TenantId, ana, fixture.Request with
        {
            Kind = EmailCampaignKind.Announcement,
            EveryoneInWorkspace = true,
            AlsoNotify = true
        }, default)).Value!;

        await fixture.Service.SendAsync(fixture.TenantId, ana, campaign.Id, new(), default);
        while (await fixture.Service.RunNextAsync("test", default)) { }

        // Opting out of promotions does not stop announcements; the suspended member is left out.
        Assert.Equal(4, fixture.Delivery.Sent.Count);
        Assert.All(fixture.Delivery.Sent, item => Assert.Null(item.Envelope.ListUnsubscribe));
        Assert.DoesNotContain("email/unsubscribe", fixture.Delivery.Sent[0].Email.Html);
        var notices = await fixture.Db.Notification.Where(notice => notice.TenantId == fixture.TenantId).ToListAsync();
        Assert.Equal(4, notices.Count);
        Assert.Contains(notices, notice => notice.Body == "Hello Chi, the new bikes are in.");
        Assert.Contains(notices, notice => notice.Title == "Spring rides for Chi");
        Assert.DoesNotContain(notices, notice => notice.Title.Contains("{{"));
    }

    [Fact]
    public async Task A_scheduled_campaign_starts_at_its_time_and_can_be_cancelled_or_reopened()
    {
        using var fixture = new Fixture();
        var (sales, ana, _, _, _, _) = await fixture.SeedAsync();
        var request = fixture.Request with { DepartmentIds = [sales] };
        var campaign = (await fixture.Service.CreateAsync(fixture.TenantId, ana, request, default)).Value!;

        Assert.Same(EmailCampaignErrors.ScheduleInPast,
            (await fixture.Service.SendAsync(fixture.TenantId, ana, campaign.Id, new(fixture.Clock.GetUtcNow().UtcDateTime.AddSeconds(30)), default)).Error);
        var scheduled = await fixture.Service.SendAsync(fixture.TenantId, ana, campaign.Id, new(fixture.Clock.GetUtcNow().UtcDateTime.AddHours(2)), default);
        Assert.Equal(EmailCampaignStatus.Scheduled, scheduled.Value!.Status);
        Assert.False(await fixture.Service.RunNextAsync("test", default));

        // Changing it sends it back to draft; scheduling again, then waiting, starts it.
        Assert.Equal(EmailCampaignStatus.Draft, (await fixture.Service.UpdateAsync(fixture.TenantId, ana, campaign.Id, request, default)).Value!.Status);
        await fixture.Service.SendAsync(fixture.TenantId, ana, campaign.Id, new(fixture.Clock.GetUtcNow().UtcDateTime.AddHours(2)), default);
        fixture.Clock.Advance(TimeSpan.FromHours(3));
        while (await fixture.Service.RunNextAsync("test", default)) { }
        Assert.Equal(EmailCampaignStatus.Sent, (await fixture.Service.GetAsync(fixture.TenantId, campaign.Id, default)).Value!.Status);
        Assert.Equal(2, fixture.Delivery.Sent.Count);

        var second = (await fixture.Service.CreateAsync(fixture.TenantId, ana, request, default)).Value!;
        await fixture.Service.SendAsync(fixture.TenantId, ana, second.Id, new(fixture.Clock.GetUtcNow().UtcDateTime.AddDays(1)), default);
        var cancelled = await fixture.Service.CancelAsync(fixture.TenantId, ana, second.Id, default);
        Assert.Equal(EmailCampaignStatus.Cancelled, cancelled.Value!.Status);
        fixture.Clock.Advance(TimeSpan.FromDays(2));
        Assert.False(await fixture.Service.RunNextAsync("test", default));
        Assert.Equal(2, fixture.Delivery.Sent.Count);
    }

    [Fact]
    public async Task The_per_minute_limit_pauses_sending_and_cancelling_skips_who_is_still_waiting()
    {
        using var fixture = new Fixture();
        var (_, ana, _, _, _, _) = await fixture.SeedAsync();
        await fixture.Db.AddAsync(new EmailSettingsEntity { TenantId = fixture.TenantId, MaxPerMinute = 2 });
        await fixture.Db.SaveChangesAsync();
        var campaign = (await fixture.Service.CreateAsync(fixture.TenantId, ana, fixture.Request with { EveryoneInWorkspace = true }, default)).Value!;
        await fixture.Service.SendAsync(fixture.TenantId, ana, campaign.Id, new(), default);

        Assert.False(await fixture.Service.RunNextAsync("test", default));
        var paused = (await fixture.Service.GetAsync(fixture.TenantId, campaign.Id, default)).Value!;
        Assert.Equal((EmailCampaignStatus.Sending, 2, 2), (paused.Status, paused.Counts.Sent, paused.Counts.Waiting));
        // Within the minute nothing is due.
        Assert.False(await fixture.Service.RunNextAsync("test", default));

        // Sending cannot be deleted; cancelling skips the one still waiting.
        var handler = new EmailCampaignDeletableHandler(fixture.Db);
        Assert.Same(EmailCampaignErrors.Sending, (await handler.TrashAsync(fixture.TenantId, campaign.Id, ana, default)).Error);
        var cancelled = (await fixture.Service.CancelAsync(fixture.TenantId, ana, campaign.Id, default)).Value!;
        Assert.Equal((EmailCampaignStatus.Cancelled, 2, 2, 0), (cancelled.Status, cancelled.Counts.Sent, cancelled.Counts.Skipped, cancelled.Counts.Waiting));
        fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.False(await fixture.Service.RunNextAsync("test", default));
        Assert.Equal(2, fixture.Delivery.Sent.Count);

        // In the trash it is hidden; restoring brings it back.
        Assert.True((await handler.TrashAsync(fixture.TenantId, campaign.Id, ana, default)).IsSuccess);
        Assert.Same(EmailCampaignErrors.NotFound, (await fixture.Service.GetAsync(fixture.TenantId, campaign.Id, default)).Error);
        Assert.Equal(campaign.Id, Assert.Single(await handler.Trash(fixture.TenantId).ToListAsync()).Id);
        Assert.True((await handler.RestoreAsync(fixture.TenantId, campaign.Id, ana, default)).IsSuccess);
        Assert.True((await fixture.Service.GetAsync(fixture.TenantId, campaign.Id, default)).IsSuccess);
        await handler.PurgeAsync(fixture.TenantId, campaign.Id, default);
        Assert.False(await fixture.Db.Set<EmailCampaignRecipientEntity>().AnyAsync());
    }

    [Fact]
    public async Task The_unsubscribe_link_changes_only_that_persons_promotions_for_that_workspace()
    {
        using var fixture = new Fixture();
        var (_, ana, binh, _, _, _) = await fixture.SeedAsync();
        var token = fixture.Tokens.Create(fixture.TenantId, binh);

        var described = (await fixture.Service.DescribeUnsubscribeAsync(token, default)).Value!;
        Assert.Equal(("Bike rental", "b•••@bikerental.example.test", false), (described.WorkspaceName, described.Email, described.Unsubscribed));
        Assert.True((await fixture.Service.UnsubscribeAsync(new(token), default)).Value!.Unsubscribed);
        Assert.False((await fixture.Service.GetPreferenceAsync(fixture.TenantId, binh, default)).Value!.Promotions);
        Assert.True((await fixture.Service.GetPreferenceAsync(fixture.TenantId, ana, default)).Value!.Promotions);
        Assert.False((await fixture.Service.UnsubscribeAsync(new(token, Unsubscribe: false), default)).Value!.Unsubscribed);
        Assert.Same(EmailCampaignErrors.InvalidLink, (await fixture.Service.UnsubscribeAsync(new("forged"), default)).Error);
    }

    [Fact]
    public async Task The_template_and_audience_are_checked_and_previews_and_tests_use_your_own_name()
    {
        using var fixture = new Fixture();
        var (_, ana, _, _, _, _) = await fixture.SeedAsync();
        Assert.Same(EmailCampaignErrors.TemplateNotFound, (await fixture.Service.CreateAsync(fixture.TenantId, ana, fixture.Request with { TemplateKey = "user.invited" }, default)).Error);
        Assert.Contains("not a member", (await fixture.Service.CreateAsync(fixture.TenantId, ana, fixture.Request with { UserIds = [Guid.NewGuid()] }, default)).Error!.Message);
        var empty = (await fixture.Service.CreateAsync(fixture.TenantId, ana, fixture.Request with { DepartmentIds = [], UserIds = [] }, default)).Value!;
        Assert.Same(EmailCampaignErrors.NoRecipients, (await fixture.Service.SendAsync(fixture.TenantId, ana, empty.Id, new(), default)).Error);
        Assert.Equal(("Spring promotion template", "Spring rides for {{first_name}}"), (empty.TemplateName, empty.Subject));

        // A template with nothing published cannot be sent.
        var draftOnly = await fixture.TemplateAsync("Draft only", publish: false);
        var unpublished = (await fixture.Service.CreateAsync(fixture.TenantId, ana, fixture.Request with { TemplateKey = draftOnly, EveryoneInWorkspace = true }, default)).Value!;
        Assert.Same(EmailCampaignErrors.TemplateNotPublished, (await fixture.Service.SendAsync(fixture.TenantId, ana, unpublished.Id, new(), default)).Error);

        var preview = (await fixture.Service.PreviewAsync(fixture.TenantId, ana, new(fixture.Request.TemplateKey, EmailCampaignKind.Promotion), default)).Value!;
        Assert.Equal(("Spring rides for Ana", "vi"), (preview.Subject, preview.Language));
        var test = await fixture.Service.SendTestAsync(fixture.TenantId, ana, new(fixture.Request.TemplateKey, EmailCampaignKind.Announcement), default);
        Assert.Equal("[Test] Spring rides for Ana", test.Value!.Subject);
        Assert.Equal("ana@bikerental.example.test", Assert.Single(fixture.Delivery.Sent).Envelope.To);
        Assert.True(await fixture.Db.Set<EmailDeliveryEntity>().AnyAsync(row => row.IsTest));

        // A template a scheduled campaign uses cannot go to the trash.
        var scheduled = (await fixture.Service.CreateAsync(fixture.TenantId, ana, fixture.Request with { EveryoneInWorkspace = true }, default)).Value!;
        await fixture.Service.SendAsync(fixture.TenantId, ana, scheduled.Id, new(fixture.Clock.GetUtcNow().UtcDateTime.AddDays(1)), default);
        EmailCustomTemplates.TryParse(fixture.Request.TemplateKey, out var templateId);
        var templates = new EmailCustomTemplateDeletableHandler(fixture.Db);
        Assert.Same(EmailCampaignErrors.TemplateInUse, (await templates.TrashAsync(fixture.TenantId, templateId, ana, default)).Error);
        await fixture.Service.CancelAsync(fixture.TenantId, ana, scheduled.Id, default);
        Assert.True((await templates.TrashAsync(fixture.TenantId, templateId, ana, default)).IsSuccess);
        Assert.Same(EmailCampaignErrors.TemplateNotFound, (await fixture.Service.PreviewAsync(fixture.TenantId, ana, new(fixture.Request.TemplateKey, EmailCampaignKind.Announcement), default)).Error);
        await templates.PurgeAsync(fixture.TenantId, templateId, default);
        Assert.False(await fixture.Db.Set<EmailTemplateContentEntity>().AnyAsync(content => content.EventKey == fixture.Request.TemplateKey));
    }

    private sealed class Fixture : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create();
        public Guid TenantId { get; } = Guid.NewGuid();
        public RecordingEmailDelivery Delivery { get; } = new() { PublicWebBaseUrl = "https://app.example.test" };
        public ManualClock Clock { get; } = new(new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero));
        public FakeTokens Tokens { get; } = new();
        public EmailCampaignService Service { get; }
        public SaveEmailCampaignRequest Request { get; private set; } = new("Spring promotion", EmailCampaignKind.Announcement, "", false, null, null);

        public Fixture()
        {
            Db.Add(new TenantEntity { Id = TenantId, Name = "Bike rental", Slug = $"bike-{TenantId:N}", AccessMode = TenantAccessMode.Private, PreferredLanguage = "vi" });
            Db.SaveChanges();
            var repository = new EmailSettingsRepository(Db);
            var templates = new EmailTemplateRepository(Db);
            var tenants = new TenantRepository(Db);
            var looks = new EmailLookResolver(repository, Delivery);
            var dispatcher = new EmailDispatcher(new EmailTemplateRenderer(templates, tenants, looks), repository, tenants, new UnitOfWork(Db), Delivery, Clock);
            Service = new EmailCampaignService(Db, dispatcher, looks, Delivery, Tokens, new NoAudit(), NullLogger<EmailCampaignService>.Instance, Clock);
            _looks = looks;
        }

        private readonly EmailLookResolver _looks;

        public EmailTemplateService Templates(Guid userId, string[] permissions)
        {
            var user = DispatchProxy.Create<ICurrentUser, BankTransferServiceTests.Handler>();
            ((BankTransferServiceTests.Handler)(object)user).InvokeHandler = (method, _) => method.Name switch
            {
                "get_Permissions" => permissions,
                "get_UserId" => userId,
                _ => null
            };
            return new EmailTemplateService(new EmailTemplateRepository(Db), new TenantRepository(Db), new UnitOfWork(Db), user, Delivery, null, _looks);
        }

        /// <summary>A workspace template, published in Vietnamese (the workspace's language) unless asked otherwise.</summary>
        public async Task<string> TemplateAsync(string name, bool publish = true)
        {
            var template = new EmailCustomTemplateEntity { TenantId = TenantId, Name = name };
            Db.Add(template);
            var key = EmailCustomTemplates.KeyOf(template.Id);
            Db.Add(publish
                ? new EmailTemplateContentEntity
                {
                    TenantId = TenantId,
                    EventKey = key,
                    Language = "vi",
                    PublishedVersion = 1,
                    PublishedAt = DateTime.UtcNow,
                    PublishedSubject = "Spring rides for {{first_name}}",
                    PublishedBody = "<p>Hello {{first_name}}, the new bikes are in.</p>"
                }
                : new EmailTemplateContentEntity { TenantId = TenantId, EventKey = key, Language = "vi", DraftSubject = "Soon", DraftBody = "<p>Soon</p>" });
            await Db.SaveChangesAsync();
            return key;
        }

        /// <summary>Sales: Ana, Binh, Dung (suspended). Chi and Em are members outside it.</summary>
        public async Task<(Guid Sales, Guid Ana, Guid Binh, Guid Chi, Guid Dung, Guid Em)> SeedAsync()
        {
            Guid Person(string first, TenantUserStatus status = TenantUserStatus.Active)
            {
                var user = new UserEntity { Email = $"{first.ToLowerInvariant()}@bikerental.example.test", FirstName = first, IsActive = true, IsVerified = true };
                Db.Add(user);
                Db.Add(new TenantUserEntity { TenantId = TenantId, UserId = user.Id, Status = status });
                return user.Id;
            }
            var (ana, binh, chi, dung, em) = (Person("Ana"), Person("Binh"), Person("Chi"), Person("Dung", TenantUserStatus.Suspended), Person("Em"));
            var sales = new DepartmentEntity { TenantId = TenantId, Name = "Sales" };
            Db.Add(sales);
            foreach (var member in new[] { ana, binh, dung })
                Db.Add(new DepartmentMemberEntity { DepartmentId = sales.Id, UserId = member, TenantId = TenantId });
            await Db.SaveChangesAsync();
            Request = Request with { TemplateKey = await TemplateAsync("Spring promotion template") };
            return (sales.Id, ana, binh, chi, dung, em);
        }

        public void Dispose() => Db.Dispose();
    }

    internal sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    internal sealed class FakeTokens : IEmailUnsubscribeTokens
    {
        public string Create(Guid tenantId, Guid userId) => $"{tenantId:N}.{userId:N}";
        public (Guid TenantId, Guid UserId)? Read(string? token) =>
            token?.Split('.') is [var tenant, var user] && Guid.TryParse(tenant, out var tenantId) && Guid.TryParse(user, out var userId)
                ? (tenantId, userId) : null;
    }

    private sealed class NoAudit : IAuditLogWriter
    {
        public Task WriteAsync(AuditLogEntry entry, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
