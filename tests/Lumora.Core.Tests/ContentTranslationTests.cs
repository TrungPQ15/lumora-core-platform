using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Lumora.AI.Platform.Abstractions.Results;
using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.Core.Application.Features.Agents.Mappings;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Application.Features.Translation;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>AI translation of content (2026-11-28, Core docs/ai-translation-plan.md), with a scripted model.</summary>
public sealed class ContentTranslationTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    [Fact]
    public async Task Texts_are_translated_into_every_language_and_broken_answers_are_asked_again_then_reported()
    {
        // Japanese drops the placeholder the first time, then keeps it; Korean always breaks the HTML of the body.
        var runtime = new TranslatorRuntime((language, items, attempt) => items.ToDictionary(item => item.Key, item => (language, item.Key, attempt) switch
        {
            ("ja", "subject", 0) => "こんにちは",
            ("ko", "body", _) => "안녕하세요",
            _ => $"[{language}] {item.Text}"
        }));
        var service = new ContentTranslationService(new Resolver(), runtime, NullLogger<ContentTranslationService>.Instance);

        var result = await service.TranslateAsync(TenantId, UserId, new("en", ["vi", "ja", "ko"],
        [
            new("subject", "Hello {{first_name}}"),
            new("body", "<p>Our <strong>new bikes</strong> are in.</p>", ContentTextFormat.Html)
        ]), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        var languages = result.Value!.Languages.ToDictionary(language => language.Language);
        Assert.Equal("[vi] Hello {{first_name}}", languages["vi"].Items["subject"]);
        Assert.Equal("[ja] Hello {{first_name}}", languages["ja"].Items["subject"]);
        Assert.Equal(["body"], languages["ko"].FailedKeys);
        Assert.False(languages["ko"].Items.ContainsKey("body"));
        Assert.Equal("Translator", result.Value.AgentName);
        // Every call names the languages, the rules and the model chosen for the function.
        Assert.All(runtime.Requests, request => Assert.Equal("gpt-luna", request.ModelDeploymentName));
        Assert.Contains("exactly as written", runtime.Requests[0].Instructions);
    }

    [Fact]
    public void Faithfulness_and_parsing_are_strict()
    {
        Assert.True(ContentTranslationService.IsFaithful(new("a", "Hi {{ first_name }}"), "Chào {{first_name}}"));
        Assert.False(ContentTranslationService.IsFaithful(new("a", "Hi {{first_name}}"), "Chào bạn"));
        Assert.False(ContentTranslationService.IsFaithful(new("a", "<p>Hi</p><br>", ContentTextFormat.Html), "<p>Chào</p>"));
        Assert.False(ContentTranslationService.IsFaithful(new("a", "Hi"), "  "));
        Assert.Equal("x", ContentTranslationService.Parse("```json\n{\"items\":[{\"key\":\"a\",\"text\":\"x\"}]}\n```")!["a"]);
        Assert.Null(ContentTranslationService.Parse("sorry"));
    }

    [Fact]
    public async Task Without_an_assigned_agent_nothing_is_called_and_bad_requests_are_refused()
    {
        var runtime = new TranslatorRuntime((language, items, _) => items.ToDictionary(item => item.Key, item => item.Text));
        var unassigned = new ContentTranslationService(new Resolver(assigned: false), runtime, NullLogger<ContentTranslationService>.Instance);
        Assert.Same(ContentTranslationErrors.NotAssigned, (await unassigned.TranslateAsync(TenantId, UserId, new("en", ["vi"], [new("a", "Hi")]), default)).Error);
        Assert.Empty(runtime.Requests);
        var service = new ContentTranslationService(new Resolver(), runtime, NullLogger<ContentTranslationService>.Instance);
        Assert.Contains("translate into", (await service.TranslateAsync(TenantId, UserId, new("en", ["fr"], [new("a", "Hi")]), default)).Error!.Message);
        Assert.Contains("unique", (await service.TranslateAsync(TenantId, UserId, new("en", ["vi"], [new("a", "Hi"), new("a", "Yo")]), default)).Error!.Message);
    }

    [Fact]
    public async Task An_email_template_is_translated_into_drafts_and_written_languages_are_kept_unless_replaced()
    {
        using var db = InMemoryAppDb.Create();
        db.Add(new TenantEntity { Id = TenantId, Name = "Bike rental", Slug = $"bike-{Guid.NewGuid():N}", AccessMode = TenantAccessMode.Private });
        var template = new EmailCustomTemplateEntity { TenantId = TenantId, Name = "Spring" };
        db.Add(template);
        var key = EmailCustomTemplates.KeyOf(template.Id);
        db.Add(new EmailTemplateContentEntity
        {
            TenantId = TenantId,
            EventKey = key,
            Language = "en",
            PublishedVersion = 1,
            PublishedAt = DateTime.UtcNow,
            PublishedSubject = "Spring rides for {{first_name}}",
            PublishedBody = "<h1>Hello {{first_name}},</h1><p>New bikes.</p>"
        });
        db.Add(new EmailTemplateContentEntity { TenantId = TenantId, EventKey = key, Language = "ja", DraftSubject = "手書き", DraftBody = "<p>手書き</p>" });
        db.SaveChanges();
        var runtime = new TranslatorRuntime((language, items, _) => items.ToDictionary(item => item.Key, item => $"[{language}] {item.Text}"));
        var service = Service(db, runtime, [Permissions.EmailTemplate.View, Permissions.EmailTemplate.Manage, Permissions.Translation.Use]);

        var result = await service.TranslateAsync(EmailTemplateScope.Tenant, TenantId, key, new("en", ["vi", "ja"]), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(["vi"], result.Value!.Translated);
        Assert.Equal(["ja"], result.Value.Skipped);
        var vi = result.Value.Template.Languages.Single(language => language.Language == "vi");
        Assert.Equal((EmailTemplateLanguageState.Draft, "[vi] Spring rides for {{first_name}}"), (vi.State, vi.Editing.Subject));
        Assert.Equal("手書き", result.Value.Template.Languages.Single(language => language.Language == "ja").Editing.Subject);

        var replaced = await service.TranslateAsync(EmailTemplateScope.Tenant, TenantId, key, new("en", ["ja"], Replace: true), default);
        Assert.Equal("[ja] Spring rides for {{first_name}}", replaced.Value!.Template.Languages.Single(language => language.Language == "ja").Editing.Subject);

        // Without the AI translation permission, nothing is translated.
        var withoutPermission = Service(db, runtime, [Permissions.EmailTemplate.View, Permissions.EmailTemplate.Manage]);
        Assert.Same(EmailTemplateErrors.Forbidden, (await withoutPermission.TranslateAsync(EmailTemplateScope.Tenant, TenantId, key, new("en", ["ko"]), default)).Error);
    }

    private static EmailTemplateService Service(CoreTestDbContext db, IAgentChatRuntime runtime, string[] permissions)
    {
        var user = DispatchProxy.Create<ICurrentUser, BankTransferServiceTests.Handler>();
        ((BankTransferServiceTests.Handler)(object)user).InvokeHandler = (method, _) => method.Name switch
        {
            "get_Permissions" => permissions,
            "get_UserId" => (Guid?)UserId,
            _ => null
        };
        return new EmailTemplateService(new EmailTemplateRepository(db), new TenantRepository(db), new UnitOfWork(db), user, null, null, null,
            new ContentTranslationService(new Resolver(), runtime, NullLogger<ContentTranslationService>.Instance));
    }

    private sealed class Resolver(bool assigned = true) : IAgentFunctionResolver
    {
        public Task<AgentFunctionTarget?> ResolveAsync(Guid tenantId, string functionKey, CancellationToken cancellationToken) =>
            Task.FromResult(assigned && functionKey == CoreAgentFunctionKeys.ContentTranslator
                ? new AgentFunctionTarget(Guid.NewGuid(), "Translator", null, "translator", null, "gpt-luna", DateTimeOffset.UtcNow)
                : null);
    }

    /// <summary>Answers each call in JSON from the language, the items asked and how many times this language was asked.</summary>
    private sealed class TranslatorRuntime(Func<string, IReadOnlyList<(string Key, string Text)>, int, Dictionary<string, string>> answer) : IAgentChatRuntime
    {
        private readonly Dictionary<string, int> _attempts = [];
        public List<FoundryChatRequest> Requests { get; } = [];

        public async IAsyncEnumerable<AiChatStreamEvent> StreamAsync(FoundryChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            using var message = JsonDocument.Parse(request.Message);
            var language = message.RootElement.GetProperty("to").GetString()!;
            var items = message.RootElement.GetProperty("items").EnumerateArray()
                .Select(item => (item.GetProperty("key").GetString()!, item.GetProperty("text").GetString()!)).ToArray();
            int attempt;
            lock (Requests)
            {
                Requests.Add(request);
                attempt = _attempts.GetValueOrDefault(language);
                _attempts[language] = attempt + 1;
            }
            var json = JsonSerializer.Serialize(new { items = answer(language, items, attempt).Select(pair => new { key = pair.Key, text = pair.Value }) });
            yield return new(Text: json, ProviderConversationId: $"c-{language}");
            yield return new(ProviderConversationId: $"c-{language}", IsCompleted: true, InputTokenCount: 10, OutputTokenCount: 5);
        }

        public Task<AiResult> DeleteConversationAsync(string providerConversationId, CancellationToken cancellationToken) =>
            Task.FromResult(AiResult.Success());
    }
}
