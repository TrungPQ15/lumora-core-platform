namespace Lumora.Core.Application.Features.EmailTemplates;

/// <summary>Which content is edited: this tenant's override or the platform default every tenant falls back to.</summary>
public enum EmailTemplateScope
{
    Tenant,
    Default
}

/// <summary>
/// BuiltIn: the default still uses the content shipped with Lumora. Inherited: the tenant has no override and uses the
/// default. Draft: edited but never published. Published: a published version is in use (it may also have a draft).
/// </summary>
public enum EmailTemplateLanguageState
{
    BuiltIn,
    Inherited,
    Draft,
    Published
}

public sealed record EmailTemplateContentResponse(string Subject, string? Preheader, string Body);

public sealed record EmailTemplateLanguageSummary(string Language, EmailTemplateLanguageState State, int Version, bool HasDraft);

/// <param name="Custom">The workspace's own template (2026-11-28), used by email campaigns.</param>
public sealed record EmailTemplateListItemResponse(
    string EventKey, string Name, IReadOnlyList<EmailTemplateLanguageSummary> Languages, DateTime? LastModifiedAt,
    string? LastModifiedBy, bool Custom = false);

/// <summary>
/// AI translation (2026-11-28): translate one language's text into others and keep it as their drafts. Languages that
/// already have their own text are skipped unless <paramref name="Replace"/> is set.
/// </summary>
public sealed record TranslateEmailTemplateRequest(string? SourceLanguage, IReadOnlyList<string>? TargetLanguages, bool Replace = false);

/// <summary>The template afterwards, and which languages got a draft, were skipped or failed.</summary>
public sealed record EmailTemplateTranslationResponse(EmailTemplateDetailResponse Template, IReadOnlyList<string> Translated,
    IReadOnlyList<string> Skipped, IReadOnlyList<string> Failed);

/// <summary>Create or rename a workspace's own template.</summary>
public sealed record SaveCustomEmailTemplateRequest(string? Name);

public sealed record EmailTemplateVariableResponse(string Name, bool Required, bool MustAppear, string Sample);

/// <summary>Editing is the draft, else the published content, else what the scope inherits; Effective is what is sent now.</summary>
public sealed record EmailTemplateLanguageResponse(
    string Language, EmailTemplateLanguageState State, int Version, bool HasDraft, EmailTemplateContentResponse Editing,
    EmailTemplateContentResponse Effective, DateTime? UpdatedAt, string? UpdatedBy);

public sealed record EmailTemplateDetailResponse(
    string EventKey, string Name, EmailTemplateScope Scope, IReadOnlyList<EmailTemplateVariableResponse> Variables,
    IReadOnlyList<EmailTemplateLanguageResponse> Languages, string? WorkspaceLanguage, bool CanEdit, bool DeliveryConfigured,
    bool Custom = false);

public sealed record SaveEmailTemplateDraftRequest(string? Subject, string? Preheader, string? Body);

public sealed record PreviewEmailTemplateRequest(string? Language, string? Subject, string? Preheader, string? Body,
    IReadOnlyDictionary<string, string>? SampleData);

public sealed record EmailTemplatePreviewResponse(string Subject, string Html, string Text);

public sealed record EmailTemplateVersionResponse(int Version, string Subject, DateTime PublishedAt, string? PublishedBy,
    bool IsCurrent);

public sealed record SendEmailTemplateTestRequest(string? Language, string? Subject, string? Preheader, string? Body,
    IReadOnlyList<string>? Recipients, IReadOnlyDictionary<string, string>? SampleData);

public sealed record EmailTemplateTestResponse(int Sent, int Skipped = 0, int Failed = 0);
