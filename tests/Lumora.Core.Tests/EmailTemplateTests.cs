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

public sealed class EmailTemplateTests
{
    private const string Key = EmailTemplateCatalog.UserInvited;

    [Fact]
    public void Every_email_has_built_in_content_in_every_language_that_passes_its_own_rules()
    {
        foreach (var definition in EmailTemplateCatalog.All)
            foreach (var language in EmailTemplateCatalog.Languages)
            {
                var text = definition.BuiltIn[language];
                Assert.Null(EmailTemplateRendering.Problem(definition, text.Subject, text.Preheader, text.Body));
            }
    }

    [Fact]
    public void Rendering_escapes_values_in_the_body_wraps_the_layout_and_derives_plain_text()
    {
        var content = new EmailTemplateText("Join {{workspace_name}}", "Hi",
            "<p>Hello <strong>{{recipient_email}}</strong></p><p><a href=\"{{accept_url}}\">Accept</a></p>");
        var values = new Dictionary<string, string>
        {
            ["workspace_name"] = "Bike & Co",
            ["recipient_email"] = "<script>x</script>",
            ["accept_url"] = "https://app.example.test/a?b=1&c=2"
        };

        var email = EmailTemplateRendering.Render(content, values, "Bike & Co", "vi");

        Assert.Equal("Join Bike & Co", email.Subject);
        Assert.Contains("&lt;script&gt;x&lt;/script&gt;", email.Html);
        Assert.DoesNotContain("<script>", email.Html);
        Assert.Contains("href=\"https://app.example.test/a?b=1&amp;c=2\"", email.Html);
        Assert.Contains("lang=\"vi\"", email.Html);
        Assert.Contains("Bike &amp; Co", email.Html);
        Assert.Contains("Accept (https://app.example.test/a?b=1&c=2)", email.Text);
        Assert.Contains("Hello <script>x</script>", email.Text);
        var unknown = EmailTemplateRendering.Problem(EmailTemplateCatalog.Invitation, "Hi {{nope}}", null, "{{accept_url}}")!;
        Assert.Equal(("EMAIL_TEMPLATE_UNKNOWN_VARIABLE", "{{nope}} is not a variable of this email.", "{{nope}}"),
            (unknown.Code, unknown.Message, unknown.Values!["variable"]));
        var missing = EmailTemplateRendering.Problem(EmailTemplateCatalog.Invitation, "Hi", null, "<p>No link</p>")!;
        Assert.Equal(("EMAIL_TEMPLATE_MISSING_VARIABLE", "The email must include {{accept_url}}."), (missing.Code, missing.Message));
        Assert.Equal(["accept_url", "expires_at"], EmailTemplateRendering.MissingValues(EmailTemplateCatalog.Invitation,
            new Dictionary<string, string> { ["workspace_name"] = "Bike", ["expires_at"] = " " }));
    }

    [Fact]
    public async Task Drafts_publish_as_versions_tenant_overrides_win_and_removing_one_falls_back_to_the_default()
    {
        using var fixture = new Fixture(Permissions.EmailTemplate.Manage, Permissions.EmailTemplate.ManageDefaults);
        var service = fixture.Service;
        var draft = new SaveEmailTemplateDraftRequest("Welcome to {{workspace_name}}", null, "<p>{{accept_url}}</p>");

        var listed = await service.ListAsync(EmailTemplateScope.Tenant, fixture.TenantId, default);
        Assert.All(listed.Single(item => item.EventKey == Key).Languages, language => Assert.Equal(EmailTemplateLanguageState.Inherited, language.State));

        var saved = (await service.SaveDraftAsync(EmailTemplateScope.Default, null, Key, "vi", draft, default)).Value!;
        var vi = saved.Languages.Single(language => language.Language == "vi");
        Assert.Equal(EmailTemplateLanguageState.Draft, vi.State);
        Assert.Equal("Welcome to {{workspace_name}}", vi.Editing.Subject);
        Assert.NotEqual(vi.Editing.Subject, vi.Effective.Subject); // still sends the built-in text
        var published = (await service.PublishAsync(EmailTemplateScope.Default, null, Key, "vi", default)).Value!;
        Assert.Equal(1, published.Languages.Single(language => language.Language == "vi").Version);
        Assert.Equal(EmailTemplateErrors.NoDraft, (await service.PublishAsync(EmailTemplateScope.Default, null, Key, "vi", default)).Error);

        // The workspace (language vi) now gets the new default.
        var rendered = await fixture.Renderer.RenderAsync(Key, fixture.TenantId, fixture.Values, default);
        Assert.Equal("Welcome to Bike rental", rendered.Value!.Subject);

        await service.SaveDraftAsync(EmailTemplateScope.Tenant, fixture.TenantId, Key, "vi",
            draft with { Subject = "Our own invitation" }, default);
        await service.PublishAsync(EmailTemplateScope.Tenant, fixture.TenantId, Key, "vi", default);
        Assert.Equal("Our own invitation", (await fixture.Renderer.RenderAsync(Key, fixture.TenantId, fixture.Values, default)).Value!.Subject);
        // Other tenants and the platform default are unaffected.
        // Without a tenant the email uses English, which still has the built-in content.
        Assert.Equal("You're invited to Bike rental", (await fixture.Renderer.RenderAsync(Key, null, fixture.Values, default)).Value!.Subject);

        await service.SaveDraftAsync(EmailTemplateScope.Tenant, fixture.TenantId, Key, "vi", draft with { Subject = "Second" }, default);
        await service.PublishAsync(EmailTemplateScope.Tenant, fixture.TenantId, Key, "vi", default);
        var versions = (await service.ListVersionsAsync(EmailTemplateScope.Tenant, fixture.TenantId, Key, "vi", default)).Value!;
        Assert.Equal([2, 1], versions.Select(version => version.Version));
        Assert.True(versions[0].IsCurrent);
        var restored = (await service.RestoreVersionAsync(EmailTemplateScope.Tenant, fixture.TenantId, Key, "vi", 1, default)).Value!;
        Assert.Equal("Our own invitation", restored.Languages.Single(language => language.Language == "vi").Editing.Subject);
        Assert.Equal("Second", (await fixture.Renderer.RenderAsync(Key, fixture.TenantId, fixture.Values, default)).Value!.Subject);
        var discarded = (await service.DiscardDraftAsync(EmailTemplateScope.Tenant, fixture.TenantId, Key, "vi", default)).Value!;
        Assert.False(discarded.Languages.Single(language => language.Language == "vi").HasDraft);

        var removed = (await service.RemoveOverrideAsync(fixture.TenantId, Key, "vi", default)).Value!;
        Assert.Equal(EmailTemplateLanguageState.Inherited, removed.Languages.Single(language => language.Language == "vi").State);
        Assert.Equal("Welcome to Bike rental", (await fixture.Renderer.RenderAsync(Key, fixture.TenantId, fixture.Values, default)).Value!.Subject);
    }

    [Fact]
    public async Task Changes_need_the_scope_permission_and_valid_content_and_tests_need_delivery()
    {
        using var tenantAdmin = new Fixture(Permissions.EmailTemplate.Manage);
        var draft = new SaveEmailTemplateDraftRequest("Hi", null, "<p>{{accept_url}}</p>");

        Assert.Equal(EmailTemplateErrors.Forbidden, (await tenantAdmin.Service.SaveDraftAsync(EmailTemplateScope.Default, null, Key, "en", draft, default)).Error);
        Assert.True((await tenantAdmin.Service.SaveDraftAsync(EmailTemplateScope.Tenant, tenantAdmin.TenantId, Key, "en", draft, default)).IsSuccess);
        Assert.Equal(EmailTemplateErrors.NotFound, (await tenantAdmin.Service.SaveDraftAsync(EmailTemplateScope.Tenant, tenantAdmin.TenantId, Key, "fr", draft, default)).Error);
        Assert.Equal(EmailTemplateErrors.InvalidSubject, (await tenantAdmin.Service.SaveDraftAsync(EmailTemplateScope.Tenant, tenantAdmin.TenantId, Key, "en", draft with { Subject = " " }, default)).Error);
        Assert.False((await tenantAdmin.Service.SaveDraftAsync(EmailTemplateScope.Tenant, tenantAdmin.TenantId, Key, "en", draft with { Body = "<p>no link</p>" }, default)).IsSuccess);

        var preview = await tenantAdmin.Service.PreviewAsync(tenantAdmin.TenantId, Key,
            new("en", "Hi {{workspace_name}}", "Pre", "<p>{{accept_url}}</p>", new Dictionary<string, string> { ["accept_url"] = "https://x.example.test" }), default);
        Assert.Equal("Hi Bike rental", preview.Value!.Subject);
        Assert.Contains("https://x.example.test", preview.Value.Html);

        var test = new SendEmailTemplateTestRequest("en", "Hi", null, "<p>{{accept_url}}</p>", ["qa@example.test"], null);
        Assert.Equal(EmailTemplateErrors.DeliveryNotConfigured, (await tenantAdmin.Service.SendTestAsync(EmailTemplateScope.Tenant, tenantAdmin.TenantId, Key, test, default)).Error);
        Assert.Equal(EmailTemplateErrors.InvalidRecipients, (await tenantAdmin.Service.SendTestAsync(EmailTemplateScope.Tenant, tenantAdmin.TenantId, Key,
            test with { Recipients = ["not-an-email"] }, default)).Error);

        using var delivering = new Fixture([Permissions.EmailTemplate.Manage], new RecordingEmailDelivery());
        var sent = await delivering.Service.SendTestAsync(EmailTemplateScope.Tenant, delivering.TenantId, Key, test with { Recipients = ["a@example.test", "A@example.test", "b@example.test"] }, default);
        Assert.Equal(2, sent.Value!.Sent);
        Assert.All(((RecordingEmailDelivery)delivering.Delivery!).Sent, item => Assert.StartsWith("[Test] ", item.Email.Subject));
    }

    private sealed class Fixture : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create();
        public Guid TenantId { get; } = Guid.NewGuid();
        public EmailTemplateService Service { get; }
        public EmailTemplateRenderer Renderer { get; }
        public IEmailDeliveryService? Delivery { get; }
        public Dictionary<string, string> Values { get; } = new()
        {
            ["workspace_name"] = "Bike rental",
            ["accept_url"] = "https://app.example.test/accept",
            ["expires_at"] = "2026-11-24 09:00 UTC"
        };

        public Fixture(params string[] permissions) : this(permissions, null) { }

        public Fixture(string[] permissions, IEmailDeliveryService? delivery)
        {
            Delivery = delivery;
            Db.Add(new TenantEntity
            {
                Id = TenantId,
                Name = "Bike rental",
                Slug = $"bike-{TenantId:N}",
                AccessMode = TenantAccessMode.Private,
                PreferredLanguage = "vi"
            });
            Db.SaveChanges();
            var repository = new EmailTemplateRepository(Db);
            var tenants = new TenantRepository(Db);
            Service = new EmailTemplateService(repository, tenants, new UnitOfWork(Db),
                Stub<ICurrentUser>((method, _) => method.Name switch
                {
                    "get_Permissions" => permissions,
                    "get_UserId" => Guid.NewGuid(),
                    _ => null
                }), delivery);
            Renderer = new EmailTemplateRenderer(repository, tenants);
        }

        public void Dispose() => Db.Dispose();
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, BankTransferServiceTests.Handler>();
        ((BankTransferServiceTests.Handler)(object)proxy).InvokeHandler = handler;
        return proxy;
    }

    [Fact]
    public void The_built_in_layout_shows_the_brand_in_a_coloured_header_with_or_without_a_logo()
    {
        var text = new EmailTemplateText("Hi", "", "<p>Body</p>");
        var named = EmailTemplateRendering.Render(text, new Dictionary<string, string>(),
            new EmailLook(null, EmailBranding.Plain("lumora Solution") with { AccentColor = "#1f5b4b" }), "vi").Html;
        Assert.Contains("class=\"brand\" style=\"background:#1f5b4b;color:#ffffff", named);
        Assert.Contains("background:#ffffff;color:#1f5b4b", named);
        Assert.Contains(">L</span>", named);
        Assert.Contains("font-size:20px;font-weight:700;color:#ffffff\">lumora Solution</span>", named);
        Assert.Contains("color:#1f5b4b;font-weight:700\">lumora Solution · Lumora</p>", named);
        Assert.Contains(".code{display:inline-block;background:#e9efed", named);

        var plain = EmailTemplateRendering.Render(text, new Dictionary<string, string>(), new EmailLook(null, EmailBranding.Plain("Lumora")), "vi").Html;
        Assert.Contains("background:#1a4d39;color:#ffffff", plain);

        var light = EmailTemplateRendering.Render(text, new Dictionary<string, string>(),
            new EmailLook(null, EmailBranding.Plain("Sun") with { AccentColor = "#fde047" }), "vi").Html;
        Assert.Contains("background:#fde047;color:#18181b", light);
        Assert.Contains("color:#52525b;font-weight:700\">Sun · Lumora</p>", light);

        var withLogo = EmailTemplateRendering.Render(text, new Dictionary<string, string>(),
            new EmailLook(null, EmailBranding.Plain("Bike & Co") with { LogoUrl = "https://cdn.example.test/logo.png" }), "vi").Html;
        Assert.Contains("background:#ffffff;border-radius:10px", withLogo);
        Assert.Contains("<img src=\"https://cdn.example.test/logo.png\" alt=\"Bike &amp; Co\" height=\"36\"", withLogo);

        var custom = EmailTemplateRendering.Render(text, new Dictionary<string, string>(),
            new EmailLook("<div>{{brand}}{{body}}</div>", EmailBranding.Plain("Bike") with { AccentColor = "#1f5b4b" }), "vi").Html;
        Assert.Contains("background:#1f5b4b;color:#ffffff;text-align:center", custom);
        Assert.Contains("color:#18181b\">Bike</span>", custom);
        var customHeader = EmailTemplateRendering.Render(text, new Dictionary<string, string>(),
            new EmailLook("<div style=\"background:{{accent_color}};color:{{accent_text}}\">{{brand_on_accent}}</div><p style=\"background:{{accent_tint}}\">{{body}}</p>",
                EmailBranding.Plain("Bike") with { AccentColor = "#1f5b4b" }), "vi").Html;
        Assert.Contains("background:#1f5b4b;color:#ffffff\"><span", customHeader);
        Assert.Contains("background:#e9efed", customHeader);

        Assert.Equal("B", System.Net.WebUtility.HtmlDecode(EmailLayouts.BrandMark("  bike", "#000000").Split('>')[1].Split('<')[0]));
        Assert.Contains("background:#1a4d39", EmailLayouts.BrandMark("X", "red"));
        Assert.Equal(EmailLayouts.DefaultAccentColor, EmailLayouts.AccentOrDefault("#18181B"));
        Assert.Equal(EmailLayouts.DefaultAccentColor, EmailLayouts.AccentOrDefault(null));
        Assert.Equal("#0e7490", EmailLayouts.AccentOrDefault("#0E7490"));
    }
}
