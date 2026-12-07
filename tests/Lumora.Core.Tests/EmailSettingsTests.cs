using System.Reflection;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Repositories;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>Records sends instead of using SMTP; addresses can be set to be refused or to fail.</summary>
internal sealed class RecordingEmailDelivery(bool configured = true) : IEmailDeliveryService
{
    public List<(EmailEnvelope Envelope, RenderedEmail Email)> Sent { get; } = [];
    public HashSet<string> Refuse { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Break { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool IsConfigured => configured;
    public string DefaultFrom => "no-reply@lumora.example.test";
    public IReadOnlyList<EmailSenderDomain> SenderDomains { get; set; } =
        [new("bikerental.example.test", "lumora", "MIIBkey", "spf.mail.example.test")];
    public string? PublicApiBaseUrl => "https://api.example.test";
    public string? PublicWebBaseUrl { get; set; }

    public Task SendAsync(EmailEnvelope envelope, RenderedEmail email, CancellationToken cancellationToken)
    {
        if (Refuse.Contains(envelope.To)) throw new EmailRecipientRejectedException($"550 {envelope.To} does not exist");
        if (Break.Contains(envelope.To)) throw new InvalidOperationException("Connection refused");
        Sent.Add((envelope, email));
        return Task.CompletedTask;
    }
}

public sealed class EmailSettingsTests
{
    private const string Key = EmailTemplateCatalog.UserInvited;

    [Fact]
    public async Task Emails_use_the_workspace_sender_and_branding_and_are_logged()
    {
        using var fixture = new Fixture();
        await fixture.Settings.UpdateAsync(fixture.TenantId, fixture.Request with
        {
            FromName = "Bike rental team",
            FromLocalPart = "hello",
            FromDomain = "BikeRental.example.test",
            ReplyTo = "help@bikerental.example.test",
            AccentColor = "#0E7490",
            SupportEmail = "support@bikerental.example.test",
            FooterText = "Bike rental, 1 Main St"
        }, default);

        var result = await fixture.Dispatcher.SendAsync(Key, fixture.TenantId, "rider@example.test", fixture.Values, default);

        Assert.Equal(EmailDispatchOutcome.Sent, result.Outcome);
        var (envelope, email) = Assert.Single(fixture.Delivery.Sent);
        Assert.Equal(new EmailEnvelope("rider@example.test", "hello@bikerental.example.test", "Bike rental team", "help@bikerental.example.test"), envelope);
        Assert.Contains("#0e7490", email.Html);
        Assert.Contains("mailto:support@bikerental.example.test", email.Html);
        Assert.Contains("Bike rental, 1 Main St", email.Html);
        Assert.Contains("Cần hỗ trợ? Gửi thư tới support@bikerental.example.test", email.Text);
        var logged = (await fixture.Settings.ListDeliveriesAsync(EmailTemplateScope.Tenant, fixture.TenantId, new(null, null, null, null, null), 1, 20, default)).Value!;
        var row = Assert.Single(logged.Data);
        Assert.Equal((EmailDeliveryStatus.Sent, "rider@example.test", "vi"), (row.Status, row.SentTo, row.Language));
    }

    [Fact]
    public async Task Suppressed_test_mode_refused_and_broken_sends_are_handled_and_logged()
    {
        using var fixture = new Fixture();
        await fixture.Settings.AddSuppressionAsync(fixture.TenantId, new("Blocked@Example.test", "Asked to stop"), default);
        fixture.Delivery.Refuse.Add("gone@example.test");
        fixture.Delivery.Break.Add("flaky@example.test");

        Assert.Equal(EmailDispatchOutcome.Skipped, (await fixture.Dispatcher.SendAsync(Key, fixture.TenantId, "blocked@example.test", fixture.Values, default)).Outcome);
        var refused = await fixture.Dispatcher.SendAsync(Key, fixture.TenantId, "gone@example.test", fixture.Values, default);
        Assert.Equal((EmailDispatchOutcome.Failed, EmailDeliveryReasons.Rejected), (refused.Outcome, refused.Reason));
        var broken = await fixture.Dispatcher.SendAsync(Key, fixture.TenantId, "flaky@example.test", fixture.Values, default);
        Assert.Equal((EmailDispatchOutcome.Failed, EmailDeliveryReasons.SmtpError), (broken.Outcome, broken.Reason));
        Assert.Empty(fixture.Delivery.Sent);

        // A refused address joins the list; a connection problem does not.
        var suppressed = (await fixture.Settings.ListSuppressionsAsync(fixture.TenantId, null, 1, 20, default)).Value!.Data;
        Assert.Equal(["gone@example.test", "blocked@example.test"], suppressed.Select(item => item.Email));
        Assert.Equal(EmailSuppressionReason.Rejected, suppressed[0].Reason);
        Assert.Equal(EmailDispatchOutcome.Skipped, (await fixture.Dispatcher.SendAsync(Key, fixture.TenantId, "gone@example.test", fixture.Values, default)).Outcome);

        await fixture.Settings.UpdateAsync(fixture.TenantId, fixture.Request with { TestMode = true, TestRecipient = "qa@bikerental.example.test" }, default);
        Assert.Equal(EmailDispatchOutcome.Sent, (await fixture.Dispatcher.SendAsync(Key, fixture.TenantId, "rider@example.test", fixture.Values, default)).Outcome);
        var (envelope, email) = Assert.Single(fixture.Delivery.Sent);
        Assert.Equal("qa@bikerental.example.test", envelope.To);
        Assert.StartsWith("[Test mode → rider@example.test] ", email.Subject);

        var stats = (await fixture.Settings.DeliveryStatsAsync(EmailTemplateScope.Tenant, fixture.TenantId, new(null, null, null, null, null), default)).Value!;
        Assert.Equal((5, 1, 2, 2), (stats.Total, stats.Sent, stats.Failed, stats.Skipped));
        var failed = (await fixture.Settings.ListDeliveriesAsync(EmailTemplateScope.Tenant, fixture.TenantId,
            new(EmailDeliveryStatus.Failed, null, "GONE", null, null), 1, 20, default)).Value!;
        Assert.Equal("gone@example.test", Assert.Single(failed.Data).Recipient);
    }

    [Fact]
    public async Task The_sending_limit_holds_emails_back_without_logging_them()
    {
        using var fixture = new Fixture();
        await fixture.Settings.UpdateAsync(fixture.TenantId, fixture.Request with { MaxPerMinute = 2 }, default);

        var outcomes = new List<EmailDispatchOutcome>();
        for (var index = 0; index < 3; index++)
            outcomes.Add((await fixture.Dispatcher.SendAsync(Key, fixture.TenantId, $"r{index}@example.test", fixture.Values, default)).Outcome);

        Assert.Equal([EmailDispatchOutcome.Sent, EmailDispatchOutcome.Sent, EmailDispatchOutcome.RateLimited], outcomes);
        Assert.Equal(2, (await fixture.Settings.DeliveryStatsAsync(EmailTemplateScope.Tenant, fixture.TenantId, new(null, null, null, null, null), default)).Value!.Total);
    }

    [Fact]
    public async Task Without_a_mail_server_emails_are_skipped_and_logged()
    {
        using var fixture = new Fixture(new RecordingEmailDelivery(configured: false));
        var result = await fixture.Dispatcher.SendAsync(Key, fixture.TenantId, "rider@example.test", fixture.Values, default);
        Assert.Equal((EmailDispatchOutcome.Skipped, EmailDeliveryReasons.NotConfigured), (result.Outcome, result.Reason));
    }

    [Fact]
    public async Task Settings_are_validated_and_need_the_manage_permission()
    {
        using var fixture = new Fixture();
        Assert.Equal("no-reply@lumora.example.test", (await fixture.Settings.GetAsync(fixture.TenantId, default)).Value!.EffectiveFrom);

        async Task<string?> Problem(UpdateEmailSettingsRequest request) =>
            (await fixture.Settings.UpdateAsync(fixture.TenantId, request, default)).Error?.Message;
        Assert.Equal("Choose one of the sender domains this server can use.", await Problem(fixture.Request with { FromLocalPart = "hi", FromDomain = "gmail.com" }));
        Assert.Equal("Enter both parts of the sender address, or neither.", await Problem(fixture.Request with { FromLocalPart = "hi" }));
        Assert.Equal("Test mode needs an address to send every email to.", await Problem(fixture.Request with { TestMode = true }));
        Assert.Equal("Enter the accent colour as #rrggbb.", await Problem(fixture.Request with { AccentColor = "teal" }));
        Assert.Equal("Keep the log for 7 to 730 days.", await Problem(fixture.Request with { RetentionDays = 1 }));
        var saved = (await fixture.Settings.UpdateAsync(fixture.TenantId, fixture.Request with { FromLocalPart = "hello", FromDomain = "bikerental.example.test" }, default)).Value!;
        Assert.Equal("hello@bikerental.example.test", saved.EffectiveFrom);

        using var viewer = new Fixture(permissions: [Permissions.EmailTemplate.View]);
        Assert.Equal(EmailSettingsErrors.Forbidden, (await viewer.Settings.UpdateAsync(viewer.TenantId, viewer.Request, default)).Error);
        Assert.Equal(EmailSettingsErrors.Forbidden, (await viewer.Settings.AddSuppressionAsync(viewer.TenantId, new("a@example.test", null), default)).Error);
        Assert.Equal(EmailSettingsErrors.Forbidden, (await viewer.Settings.ListDeliveriesAsync(EmailTemplateScope.Default, viewer.TenantId, new(null, null, null, null, null), 1, 20, default)).Error);
    }

    [Fact]
    public async Task The_layout_is_versioned_validated_and_wraps_every_email()
    {
        using var fixture = new Fixture();
        Assert.Equal(0, (await fixture.Settings.GetLayoutAsync(default)).Version);
        Assert.Equal("The layout must contain {{body}} exactly once.",
            (await fixture.Settings.SaveLayoutAsync(new("<html>no body</html>", null), default)).Error!.Message);
        Assert.Equal("{{nope}} is not a layout slot.",
            (await fixture.Settings.SaveLayoutAsync(new("<div>{{body}}{{nope}}</div>", null), default)).Error!.Message);

        await fixture.Settings.SaveLayoutAsync(new("<main data-layout=\"one\">{{brand}}{{body}}{{footer}}</main>", "First"), default);
        await fixture.Settings.SaveLayoutAsync(new("<main data-layout=\"two\">{{body}}</main>", null), default);
        await fixture.Dispatcher.SendAsync(Key, fixture.TenantId, "rider@example.test", fixture.Values, default);
        Assert.StartsWith("<main data-layout=\"two\">", fixture.Delivery.Sent[0].Email.Html);

        var restored = (await fixture.Settings.RestoreLayoutAsync(1, default)).Value!;
        Assert.Equal(3, restored.Version);
        Assert.Contains("data-layout=\"one\"", restored.Html);
        Assert.Equal([3, 2, 1], (await fixture.Settings.ListLayoutVersionsAsync(default)).Select(version => version.Version));
        var preview = (await fixture.Settings.PreviewLayoutAsync(fixture.TenantId, new("<section>{{workspace_name}}|{{body}}</section>"), default)).Value!;
        Assert.StartsWith("<section>Bike rental|", preview.Html);

        using var tenantAdmin = new Fixture(permissions: [Permissions.EmailTemplate.Manage]);
        Assert.Equal(EmailSettingsErrors.Forbidden, (await tenantAdmin.Settings.SaveLayoutAsync(new("{{body}}", null), default)).Error);
    }

    [Fact]
    public async Task Domains_show_the_records_to_add_and_what_dns_has_now()
    {
        using var fixture = new Fixture();
        fixture.Dns.Records["bikerental.example.test"] = ["v=spf1 include:spf.mail.example.test ~all"];
        fixture.Dns.Records["lumora._domainkey.bikerental.example.test"] = ["v=DKIM1; k=rsa; p=OTHER"];
        fixture.Dns.Failing.Add("_dmarc.bikerental.example.test");

        var domain = Assert.Single(await fixture.Settings.CheckDomainsAsync(default));

        Assert.False(domain.Ready);
        Assert.Equal([EmailDnsRecordStatus.Verified, EmailDnsRecordStatus.Mismatch, EmailDnsRecordStatus.LookupFailed],
            domain.Records.Select(record => record.Status));
        Assert.Equal("v=DKIM1; k=rsa; p=MIIBkey", domain.Records[1].Value);
        Assert.Equal(EmailSettingsService.DmarcValue, domain.Records[2].Value);
    }

    [Fact]
    public void Csv_cells_are_quoted_and_cannot_start_a_formula()
    {
        Assert.Equal("\"a,b\"", EmailSettingsService.Csv("a,b"));
        Assert.Equal("\"say \"\"hi\"\"\"", EmailSettingsService.Csv("say \"hi\""));
        Assert.Equal("'=HYPERLINK(1)", EmailSettingsService.Csv("=HYPERLINK(1)"));
    }

    private sealed class FakeDns : IDnsTxtLookup
    {
        public Dictionary<string, string[]> Records { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Failing { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<DnsTxtResult> LookupAsync(string name, CancellationToken cancellationToken) =>
            Task.FromResult(Failing.Contains(name)
                ? new DnsTxtResult(false, [], "timeout")
                : new DnsTxtResult(true, Records.TryGetValue(name, out var found) ? found : []));
    }

    private sealed class Fixture : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create();
        public Guid TenantId { get; } = Guid.NewGuid();
        public RecordingEmailDelivery Delivery { get; }
        public FakeDns Dns { get; } = new();
        public EmailSettingsService Settings { get; }
        public EmailDispatcher Dispatcher { get; }
        public UpdateEmailSettingsRequest Request { get; } = new(null, null, null, null, true, null, null, null, 90, 60, false, null, false);
        public Dictionary<string, string> Values { get; } = new()
        {
            ["workspace_name"] = "Bike rental",
            ["accept_url"] = "https://app.example.test/accept",
            ["expires_at"] = "2026-11-24 09:00 UTC"
        };

        public Fixture(RecordingEmailDelivery? delivery = null, string[]? permissions = null)
        {
            Delivery = delivery ?? new RecordingEmailDelivery();
            Db.Add(new TenantEntity
            {
                Id = TenantId,
                Name = "Bike rental",
                Slug = $"bike-{TenantId:N}",
                AccessMode = TenantAccessMode.Private,
                PreferredLanguage = "vi"
            });
            Db.SaveChanges();
            var templates = new EmailTemplateRepository(Db);
            var tenants = new TenantRepository(Db);
            var repository = new EmailSettingsRepository(Db);
            var unitOfWork = new UnitOfWork(Db);
            var granted = permissions ?? [Permissions.EmailTemplate.View, Permissions.EmailTemplate.Manage, Permissions.EmailTemplate.ManageDefaults];
            var user = Stub<ICurrentUser>((method, _) => method.Name switch
            {
                "get_Permissions" => granted,
                "get_UserId" => Guid.NewGuid(),
                _ => null
            });
            Settings = new EmailSettingsService(repository, templates, tenants, unitOfWork, user, Delivery, Dns);
            var renderer = new EmailTemplateRenderer(templates, tenants, new EmailLookResolver(repository, Delivery));
            Dispatcher = new EmailDispatcher(renderer, repository, tenants, unitOfWork, Delivery);
        }

        public void Dispose() => Db.Dispose();
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, BankTransferServiceTests.Handler>();
        ((BankTransferServiceTests.Handler)(object)proxy).InvokeHandler = handler;
        return proxy;
    }
}
