using System.Reflection;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Application.Features.Legal;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Repositories;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class LegalDocumentTests
{
    [Fact]
    public void Every_document_has_built_in_text_with_a_title_in_every_language()
    {
        foreach (var kind in LegalCatalog.Kinds)
            foreach (var language in EmailTemplateCatalog.Languages)
            {
                var text = LegalCatalog.BuiltIn(kind, language);
                Assert.False(string.IsNullOrWhiteSpace(text.Title), $"{kind} {language}");
                Assert.True(text.Body.Length > 1000, $"{kind} {language}");
                Assert.DoesNotContain("# ", text.Body.Split('\n')[0]);
            }
        Assert.Equal("Chính sách quyền riêng tư", LegalCatalog.BuiltIn(LegalDocumentKind.Privacy, "vi").Title);
        Assert.Equal("利用規約", LegalCatalog.BuiltIn(LegalDocumentKind.Terms, "ja").Title);
    }

    [Fact]
    public async Task Drafts_publish_as_versions_and_languages_without_a_draft_keep_their_text()
    {
        using var fixture = new Fixture(Permissions.Legal.Manage);
        var service = fixture.Service;
        var builtIn = (await service.GetPublicAsync(null, LegalDocumentKind.Terms, "vi", null, default)).Value!;
        Assert.Equal((0, "Điều khoản sử dụng"), (builtIn.Version, builtIn.Title));

        Assert.Equal(LegalErrors.NoDraft, (await service.PublishAsync(LegalDocumentScope.Platform, LegalDocumentKind.Terms, new(null, false), default)).Error);
        Assert.Equal(LegalErrors.InvalidTitle, (await service.SaveDraftAsync(LegalDocumentScope.Platform, LegalDocumentKind.Terms, "en", new(" ", "Body"), default)).Error);
        var admin = (await service.SaveDraftAsync(LegalDocumentScope.Platform, LegalDocumentKind.Terms, "en", new("Terms v1", "New English terms"), default)).Value!;
        Assert.True(admin.Languages.Single(language => language.Language == "en").HasDraft);
        Assert.Equal("Terms of Use", admin.Languages.Single(language => language.Language == "en").PublishedTitle);

        var published = (await service.PublishAsync(LegalDocumentScope.Platform, LegalDocumentKind.Terms, new("Clearer refunds", true), default)).Value!;
        Assert.Equal((1, 1), (published.Version, published.RequiredVersion));
        Assert.All(published.Languages, language => Assert.False(language.HasDraft));
        Assert.Equal("Terms v1", (await service.GetPublicAsync(null, LegalDocumentKind.Terms, "en", null, default)).Value!.Title);
        // Vietnamese had no draft, so version 1 keeps the built-in Vietnamese text.
        Assert.Equal("Điều khoản sử dụng", (await service.GetPublicAsync(null, LegalDocumentKind.Terms, "vi", null, default)).Value!.Title);
        Assert.Equal("Terms of Use", (await service.GetPublicAsync(null, LegalDocumentKind.Terms, "en", 0, default)).Value!.Title);
        Assert.Equal(LegalErrors.NotFound, (await service.GetPublicAsync(null, LegalDocumentKind.Terms, "en", 9, default)).Error);
        Assert.Equal([1], (await service.ListVersionsAsync(LegalDocumentScope.Platform, LegalDocumentKind.Terms, default)).Value!.Select(version => version.Version));

        using var viewer = new Fixture();
        Assert.Equal(LegalErrors.Forbidden, (await viewer.Service.SaveDraftAsync(LegalDocumentScope.Platform, LegalDocumentKind.Terms, "en", new("T", "B"), default)).Error);
    }

    [Fact]
    public async Task Users_accept_once_and_again_only_when_a_version_asks_for_it()
    {
        using var fixture = new Fixture(Permissions.Legal.Manage);
        var service = fixture.Service;
        var user = fixture.UserId;

        Assert.Equal(2, (await service.PendingAsync(user, null, "en", default)).Count);
        await service.AcceptAsync(user, null, null, default);
        Assert.Empty(await service.PendingAsync(user, null, "en", default));

        // A version that does not ask for acceptance changes nothing for the user.
        await service.SaveDraftAsync(LegalDocumentScope.Platform, LegalDocumentKind.Privacy, "en", new("Privacy", "Typo fixed"), default);
        await service.PublishAsync(LegalDocumentScope.Platform, LegalDocumentKind.Privacy, new(null, false), default);
        Assert.Empty(await service.PendingAsync(user, null, "en", default));

        await service.SaveDraftAsync(LegalDocumentScope.Platform, LegalDocumentKind.Privacy, "en", new("Privacy", "New AI provider"), default);
        await service.PublishAsync(LegalDocumentScope.Platform, LegalDocumentKind.Privacy, new("We added an AI provider.", true), default);
        var pending = Assert.Single(await service.PendingAsync(user, null, "en", default));
        Assert.Equal((LegalDocumentKind.Privacy, 2, "We added an AI provider."), (pending.Kind, pending.Version, pending.Note));

        await service.AcceptAsync(user, null, [LegalDocumentKind.Privacy], default);
        await service.AcceptAsync(user, null, [LegalDocumentKind.Privacy], default);
        Assert.Empty(await service.PendingAsync(user, null, "en", default));
        Assert.Equal(3, fixture.Db.Set<LegalAcceptanceEntity>().Count());
    }

    [Fact]
    public async Task A_tenant_can_publish_its_own_documents_which_its_members_accept_separately()
    {
        using var fixture = new Fixture(Permissions.Legal.Manage);
        var service = fixture.Service;
        var (user, tenant) = (fixture.UserId, fixture.TenantId);
        await service.AcceptAsync(user, tenant, null, default);
        Assert.Empty(await service.PendingAsync(user, tenant, "en", default));

        // Until the tenant publishes its own, it shows the platform's text, which its drafts start from.
        var inherited = (await service.GetAdminAsync(LegalDocumentScope.Tenant, LegalDocumentKind.Terms, default)).Value!;
        Assert.False(inherited.IsTenantCustomized);
        Assert.Equal("Terms of Use", inherited.Languages.Single(language => language.Language == "en").Title);
        Assert.False((await service.GetPublicAsync(tenant, LegalDocumentKind.Terms, "en", null, default)).Value!.IsTenantDocument);

        await service.SaveDraftAsync(LegalDocumentScope.Tenant, LegalDocumentKind.Terms, "en", new("Ads terms", "No misuse of the tool."), default);
        var own = (await service.PublishAsync(LegalDocumentScope.Tenant, LegalDocumentKind.Terms, new(null, false), default)).Value!;
        Assert.Equal((1, true), (own.Version, own.IsTenantCustomized));

        var inTenant = (await service.GetPublicAsync(tenant, LegalDocumentKind.Terms, "en", null, default)).Value!;
        Assert.Equal(("Ads terms", true), (inTenant.Title, inTenant.IsTenantDocument));
        // Languages it did not edit start from the platform's text; other tenants and the platform are unchanged.
        Assert.Equal("Điều khoản sử dụng", (await service.GetPublicAsync(tenant, LegalDocumentKind.Terms, "vi", null, default)).Value!.Title);
        Assert.Equal("Terms of Use", (await service.GetPublicAsync(null, LegalDocumentKind.Terms, "en", null, default)).Value!.Title);
        Assert.Equal("Terms of Use", (await service.GetPublicAsync(Guid.NewGuid(), LegalDocumentKind.Terms, "en", null, default)).Value!.Title);

        // Its members accept the tenant's Terms on their own; the platform's acceptance does not count for it.
        var pending = Assert.Single(await service.PendingAsync(user, tenant, "en", default));
        Assert.Equal((LegalDocumentKind.Terms, 1, "Ads terms"), (pending.Kind, pending.Version, pending.Title));
        Assert.Empty(await service.PendingAsync(user, null, "en", default));
        await service.AcceptAsync(user, tenant, null, default);
        Assert.Empty(await service.PendingAsync(user, tenant, "en", default));

        // Back to the platform's document.
        var removed = (await service.RemoveTenantDocumentAsync(LegalDocumentKind.Terms, default)).Value!;
        Assert.False(removed.IsTenantCustomized);
        Assert.Equal("Terms of Use", (await service.GetPublicAsync(tenant, LegalDocumentKind.Terms, "en", null, default)).Value!.Title);
        Assert.Empty(await service.PendingAsync(user, tenant, "en", default));
    }

    [Fact]
    public void Email_footers_link_to_the_legal_pages_when_the_web_address_is_known()
    {
        var (privacy, terms) = EmailLayouts.LegalUrls("https://app.example.test", "vi");
        Assert.Equal("https://app.example.test/privacy?lang=vi", privacy);
        Assert.Equal("https://app.example.test/terms?lang=vi", terms);
        Assert.Equal((null, null), EmailLayouts.LegalUrls(null, "vi"));

        var branding = EmailBranding.Plain("Bike rental") with { PrivacyUrl = privacy, TermsUrl = terms };
        var email = EmailTemplateRendering.Render(new EmailTemplateText("Hi", "", "<p>Body</p>"), new Dictionary<string, string>(),
            new EmailLook(null, branding), "vi");
        Assert.Contains("href=\"https://app.example.test/privacy?lang=vi\">Chính sách quyền riêng tư</a>", System.Net.WebUtility.HtmlDecode(email.Html));
        Assert.Contains("Điều khoản sử dụng: https://app.example.test/terms?lang=vi", email.Text);
        var without = EmailTemplateRendering.Render(new EmailTemplateText("Hi", "", "<p>Body</p>"), new Dictionary<string, string>(),
            new EmailLook(null, EmailBranding.Plain("Bike rental")), "vi");
        Assert.DoesNotContain("/privacy", without.Html);
    }

    private sealed class Fixture : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create();
        public Guid UserId { get; } = Guid.NewGuid();
        public Guid TenantId { get; } = Guid.NewGuid();
        public LegalDocumentService Service { get; }

        public Fixture(params string[] permissions)
        {
            Db.Add(new UserEntity { Id = UserId, Email = "rider@example.test", IsActive = true, IsVerified = true });
            Db.SaveChanges();
            var user = Stub<ICurrentUser>((method, _) => method.Name switch
            {
                "get_Permissions" => permissions,
                "get_UserId" => UserId,
                "get_TenantId" => (Guid?)TenantId,
                _ => null
            });
            Service = new LegalDocumentService(new LegalDocumentRepository(Db), new EmailTemplateRepository(Db), new UnitOfWork(Db), user);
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
