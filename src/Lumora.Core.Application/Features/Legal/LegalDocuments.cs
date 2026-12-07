using System.Reflection;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Legal;

public sealed record LegalText(string Title, string Body);

/// <summary>The built-in Privacy Policy and Terms of Use (version 0), shipped as Markdown in every language.</summary>
public static class LegalCatalog
{
    public static readonly IReadOnlyList<LegalDocumentKind> Kinds = [LegalDocumentKind.Privacy, LegalDocumentKind.Terms];
    private static readonly Dictionary<(LegalDocumentKind, string), LegalText> BuiltInTexts = Load();

    public static LegalText BuiltIn(LegalDocumentKind kind, string language) =>
        BuiltInTexts.TryGetValue((kind, language), out var text) ? text : BuiltInTexts[(kind, EmailTemplateCatalog.FallbackLanguage)];

    /// <summary>Splits "# Title" from the body of a Markdown document.</summary>
    public static LegalText Parse(string markdown)
    {
        var text = markdown.Replace("\r\n", "\n").Trim();
        if (!text.StartsWith("# ", StringComparison.Ordinal)) return new(string.Empty, text);
        var end = text.IndexOf('\n');
        return end < 0 ? new(text[2..].Trim(), string.Empty) : new(text[2..end].Trim(), text[(end + 1)..].Trim());
    }

    public static string Slug(LegalDocumentKind kind) => kind == LegalDocumentKind.Privacy ? "privacy" : "terms";

    public static bool TryParseKind(string? value, out LegalDocumentKind kind)
    {
        kind = value?.ToLowerInvariant() switch
        {
            "privacy" => LegalDocumentKind.Privacy,
            "terms" => LegalDocumentKind.Terms,
            _ => default
        };
        return kind != default;
    }

    private static Dictionary<(LegalDocumentKind, string), LegalText> Load()
    {
        var assembly = typeof(LegalCatalog).Assembly;
        var texts = new Dictionary<(LegalDocumentKind, string), LegalText>();
        foreach (var kind in Kinds)
            foreach (var language in EmailTemplateCatalog.Languages)
            {
                using var stream = assembly.GetManifestResourceStream($"Legal.{Slug(kind)}.{language}.md");
                if (stream is null) continue;
                using var reader = new StreamReader(stream);
                texts[(kind, language)] = Parse(reader.ReadToEnd());
            }
        return texts;
    }
}

/// <summary>
/// Whose documents an admin reads or edits: the platform's (used by every tenant without its own) or the current
/// tenant's own.
/// </summary>
public enum LegalDocumentScope
{
    Platform,
    Tenant
}

public sealed record LegalDocumentResponse(
    LegalDocumentKind Kind,
    int Version,
    string Language,
    string Title,
    string Body,
    DateTime? PublishedAt,
    // The requested language has no text in this version, so this is English.
    bool IsFallback,
    // The tenant's own document, not the platform's.
    bool IsTenantDocument = false);

public sealed record LegalLanguageResponse(string Language, string Title, string Body, bool HasDraft, DateTime? DraftUpdatedAt,
    string? DraftUpdatedBy, string PublishedTitle);

/// <summary>
/// In the tenant scope, <see cref="IsTenantCustomized"/> false means the tenant has published nothing of its own yet: the
/// texts shown are the platform's, in force in this tenant, and are the starting point of its drafts.
/// </summary>
public sealed record LegalDocumentAdminResponse(LegalDocumentKind Kind, int Version, DateTime? PublishedAt, int RequiredVersion,
    IReadOnlyList<LegalLanguageResponse> Languages, LegalDocumentScope Scope = LegalDocumentScope.Platform,
    Guid? TenantId = null, bool IsTenantCustomized = false);

public sealed record SaveLegalDraftRequest(string? Title, string? Body);

public sealed record PublishLegalDocumentRequest(string? Note, bool RequiresAcceptance);

public sealed record LegalVersionResponse(int Version, string? Note, bool RequiresAcceptance, DateTime PublishedAt, string? PublishedBy,
    bool IsCurrent);

public sealed record PendingLegalDocument(LegalDocumentKind Kind, int Version, string Title, string? Note);

public sealed record AcceptLegalDocumentsRequest(IReadOnlyList<LegalDocumentKind>? Kinds);

public static class LegalErrors
{
    public static readonly AppError NotFound = new("LEGAL_NOT_FOUND", "This document or version does not exist.", ErrorType.NotFound);
    public static readonly AppError Forbidden = new("LEGAL_FORBIDDEN", "You cannot change the legal documents.", ErrorType.Forbidden);
    public static readonly AppError InvalidTitle = new("LEGAL_INVALID_TITLE", "The title needs 1 to 200 characters.", ErrorType.Validation);
    public static readonly AppError InvalidBody = new("LEGAL_INVALID_BODY", "The text needs 1 to 200,000 characters.", ErrorType.Validation);
    public static readonly AppError NoDraft = new("LEGAL_NO_DRAFT", "There is no draft to publish.", ErrorType.Conflict);
    public static readonly AppError InvalidNote = new("LEGAL_INVALID_NOTE", "The note can have at most 500 characters.", ErrorType.Validation);
    public static readonly AppError NoTenant = new("LEGAL_NO_TENANT", "Choose a tenant to edit its own documents.", ErrorType.Validation);
}

public interface ILegalDocumentService
{
    /// <summary>The document in force in <paramref name="tenantId"/>: the tenant's own when it published one, otherwise the platform's.</summary>
    Task<Result<LegalDocumentResponse>> GetPublicAsync(Guid? tenantId, LegalDocumentKind kind, string? language, int? version,
        CancellationToken cancellationToken);
    Task<Result<LegalDocumentAdminResponse>> GetAdminAsync(LegalDocumentScope scope, LegalDocumentKind kind, CancellationToken cancellationToken);
    Task<Result<LegalDocumentAdminResponse>> SaveDraftAsync(LegalDocumentScope scope, LegalDocumentKind kind, string language,
        SaveLegalDraftRequest request, CancellationToken cancellationToken);
    Task<Result<LegalDocumentAdminResponse>> DiscardDraftAsync(LegalDocumentScope scope, LegalDocumentKind kind, string language,
        CancellationToken cancellationToken);
    Task<Result<LegalDocumentAdminResponse>> PublishAsync(LegalDocumentScope scope, LegalDocumentKind kind,
        PublishLegalDocumentRequest request, CancellationToken cancellationToken);
    /// <summary>Removes the current tenant's own document (versions and drafts); the tenant uses the platform's again.</summary>
    Task<Result<LegalDocumentAdminResponse>> RemoveTenantDocumentAsync(LegalDocumentKind kind, CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<LegalVersionResponse>>> ListVersionsAsync(LegalDocumentScope scope, LegalDocumentKind kind,
        CancellationToken cancellationToken);
    /// <summary>The documents in force in <paramref name="tenantId"/> the user still has to accept.</summary>
    Task<IReadOnlyList<PendingLegalDocument>> PendingAsync(Guid userId, Guid? tenantId, string? language, CancellationToken cancellationToken);
    /// <summary>Records that the user accepted the current version in force in <paramref name="tenantId"/> of each document (all when none are named).</summary>
    Task AcceptAsync(Guid userId, Guid? tenantId, IReadOnlyList<LegalDocumentKind>? kinds, CancellationToken cancellationToken);
}

/// <summary>
/// Privacy Policy and Terms of Use: drafts per language, published versions (all languages together, version 0 is the
/// built-in text), public reading and each user's acceptance. The platform keeps one set; a tenant may publish its own,
/// which then replaces the platform's in that tenant (its members accept it separately). Editing needs
/// CAN_MANAGE_LEGAL_DOCUMENTS.
/// </summary>
public sealed class LegalDocumentService(
    ILegalDocumentRepository repository,
    IEmailTemplateRepository users,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider? clock = null) : ILegalDocumentService
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<Result<LegalDocumentResponse>> GetPublicAsync(Guid? tenantId, LegalDocumentKind kind, string? language,
        int? version, CancellationToken cancellationToken)
    {
        var owner = await OwnerInForceAsync(tenantId, kind, cancellationToken);
        var requested = EmailTemplateCatalog.IsLanguage(language) ? language! : EmailTemplateCatalog.FallbackLanguage;
        var published = version is int number
            ? number == 0 ? null : await repository.GetVersionAsync(owner, kind, number, cancellationToken)
            : await repository.LatestVersionAsync(owner, kind, cancellationToken);
        if (version is > 0 && published is null) return Result<LegalDocumentResponse>.Failure(LegalErrors.NotFound);
        if (published is null)
        {
            var builtIn = LegalCatalog.BuiltIn(kind, requested);
            return Result<LegalDocumentResponse>.Success(new(kind, 0, requested, builtIn.Title, builtIn.Body, null, false));
        }
        var texts = await repository.ListTextsAsync(published.Id, cancellationToken);
        var text = texts.FirstOrDefault(item => item.Language == requested)
            ?? texts.FirstOrDefault(item => item.Language == EmailTemplateCatalog.FallbackLanguage) ?? texts.First();
        return Result<LegalDocumentResponse>.Success(new(kind, published.Version, text.Language, text.Title, text.Body,
            published.PublishedAt, text.Language != requested, owner is not null));
    }

    public async Task<Result<LegalDocumentAdminResponse>> GetAdminAsync(LegalDocumentScope scope, LegalDocumentKind kind,
        CancellationToken cancellationToken) =>
        OwnerOf(scope, out var owner) is { } error
            ? Result<LegalDocumentAdminResponse>.Failure(error)
            : Result<LegalDocumentAdminResponse>.Success(await AdminViewAsync(scope, owner, kind, cancellationToken));

    public async Task<Result<LegalDocumentAdminResponse>> SaveDraftAsync(LegalDocumentScope scope, LegalDocumentKind kind,
        string language, SaveLegalDraftRequest request, CancellationToken cancellationToken)
    {
        if (!CanManage) return Result<LegalDocumentAdminResponse>.Failure(LegalErrors.Forbidden);
        if (OwnerOf(scope, out var owner) is { } scopeError) return Result<LegalDocumentAdminResponse>.Failure(scopeError);
        if (!EmailTemplateCatalog.IsLanguage(language)) return Result<LegalDocumentAdminResponse>.Failure(LegalErrors.NotFound);
        var title = request.Title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > LegalDocumentDraftEntity.MaxTitleLength)
            return Result<LegalDocumentAdminResponse>.Failure(LegalErrors.InvalidTitle);
        if (string.IsNullOrWhiteSpace(request.Body) || request.Body.Length > LegalDocumentDraftEntity.MaxBodyLength)
            return Result<LegalDocumentAdminResponse>.Failure(LegalErrors.InvalidBody);
        var draft = await repository.GetDraftAsync(owner, kind, language, cancellationToken);
        if (draft is null)
        {
            draft = new LegalDocumentDraftEntity { TenantId = owner, Kind = kind, Language = language };
            await repository.AddDraftAsync(draft, cancellationToken);
        }
        draft.Title = title;
        draft.Body = request.Body.Replace("\r\n", "\n").Trim();
        draft.UpdatedAt = Now;
        draft.UpdatedByUserId = currentUser.UserId;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<LegalDocumentAdminResponse>.Success(await AdminViewAsync(scope, owner, kind, cancellationToken));
    }

    public async Task<Result<LegalDocumentAdminResponse>> DiscardDraftAsync(LegalDocumentScope scope, LegalDocumentKind kind,
        string language, CancellationToken cancellationToken)
    {
        if (!CanManage) return Result<LegalDocumentAdminResponse>.Failure(LegalErrors.Forbidden);
        if (OwnerOf(scope, out var owner) is { } scopeError) return Result<LegalDocumentAdminResponse>.Failure(scopeError);
        var draft = await repository.GetDraftAsync(owner, kind, language, cancellationToken);
        if (draft is not null)
        {
            repository.RemoveDrafts([draft]);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        return Result<LegalDocumentAdminResponse>.Success(await AdminViewAsync(scope, owner, kind, cancellationToken));
    }

    public async Task<Result<LegalDocumentAdminResponse>> PublishAsync(LegalDocumentScope scope, LegalDocumentKind kind,
        PublishLegalDocumentRequest request, CancellationToken cancellationToken)
    {
        if (!CanManage) return Result<LegalDocumentAdminResponse>.Failure(LegalErrors.Forbidden);
        if (OwnerOf(scope, out var owner) is { } scopeError) return Result<LegalDocumentAdminResponse>.Failure(scopeError);
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (note is { Length: > LegalDocumentVersionEntity.MaxNoteLength }) return Result<LegalDocumentAdminResponse>.Failure(LegalErrors.InvalidNote);
        var drafts = await repository.ListDraftsAsync(owner, kind, cancellationToken);
        if (drafts.Count == 0) return Result<LegalDocumentAdminResponse>.Failure(LegalErrors.NoDraft);
        var latest = await repository.LatestVersionAsync(owner, kind, cancellationToken);
        // A tenant's first version starts from the platform's texts in the languages it did not edit.
        var basis = latest ?? (owner is null ? null : await repository.LatestVersionAsync(null, kind, cancellationToken));
        var previous = basis is null ? [] : await repository.ListTextsAsync(basis.Id, cancellationToken);
        var version = new LegalDocumentVersionEntity
        {
            TenantId = owner,
            Kind = kind,
            Version = (latest?.Version ?? 0) + 1,
            Note = note,
            RequiresAcceptance = request.RequiresAcceptance,
            PublishedAt = Now,
            PublishedByUserId = currentUser.UserId
        };
        // A language without a draft keeps the text it had, so every version is complete in every language.
        var texts = EmailTemplateCatalog.Languages.Select(language =>
        {
            var draft = drafts.FirstOrDefault(item => item.Language == language);
            var text = draft is not null ? new LegalText(draft.Title, draft.Body) : Published(previous, kind, language);
            return new LegalDocumentTextEntity { VersionId = version.Id, Language = language, Title = text.Title, Body = text.Body };
        }).ToArray();
        await repository.AddVersionAsync(version, texts, cancellationToken);
        repository.RemoveDrafts(drafts);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<LegalDocumentAdminResponse>.Success(await AdminViewAsync(scope, owner, kind, cancellationToken));
    }

    public async Task<Result<LegalDocumentAdminResponse>> RemoveTenantDocumentAsync(LegalDocumentKind kind,
        CancellationToken cancellationToken)
    {
        if (!CanManage) return Result<LegalDocumentAdminResponse>.Failure(LegalErrors.Forbidden);
        if (OwnerOf(LegalDocumentScope.Tenant, out var owner) is { } scopeError) return Result<LegalDocumentAdminResponse>.Failure(scopeError);
        await repository.RemoveTenantDocumentAsync(owner!.Value, kind, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<LegalDocumentAdminResponse>.Success(
            await AdminViewAsync(LegalDocumentScope.Tenant, owner, kind, cancellationToken));
    }

    public async Task<Result<IReadOnlyList<LegalVersionResponse>>> ListVersionsAsync(LegalDocumentScope scope,
        LegalDocumentKind kind, CancellationToken cancellationToken)
    {
        if (OwnerOf(scope, out var owner) is { } scopeError) return Result<IReadOnlyList<LegalVersionResponse>>.Failure(scopeError);
        var versions = await repository.ListVersionsAsync(owner, kind, cancellationToken);
        var people = await users.UserEmailsAsync(versions.Select(item => item.PublishedByUserId).OfType<Guid>().Distinct().ToArray(),
            cancellationToken);
        var current = versions.Count == 0 ? 0 : versions.Max(item => item.Version);
        return Result<IReadOnlyList<LegalVersionResponse>>.Success(versions.Select(item => new LegalVersionResponse(item.Version,
            item.Note, item.RequiresAcceptance, item.PublishedAt,
            item.PublishedByUserId is Guid by && people.TryGetValue(by, out var email) ? email : null, item.Version == current)).ToArray());
    }

    public async Task<IReadOnlyList<PendingLegalDocument>> PendingAsync(Guid userId, Guid? tenantId, string? language,
        CancellationToken cancellationToken)
    {
        var pending = new List<PendingLegalDocument>();
        foreach (var kind in LegalCatalog.Kinds)
        {
            var owner = await OwnerInForceAsync(tenantId, kind, cancellationToken);
            var accepted = await repository.AcceptedVersionsAsync(userId, owner, cancellationToken);
            var required = await repository.RequiredVersionAsync(owner, kind, cancellationToken);
            if (accepted.TryGetValue(kind, out var version) && version >= required) continue;
            var latest = await repository.LatestVersionAsync(owner, kind, cancellationToken);
            var document = (await GetPublicAsync(tenantId, kind, language, null, cancellationToken)).Value!;
            pending.Add(new(kind, latest?.Version ?? 0, document.Title, accepted.ContainsKey(kind) ? latest?.Note : null));
        }
        return pending;
    }

    public async Task AcceptAsync(Guid userId, Guid? tenantId, IReadOnlyList<LegalDocumentKind>? kinds,
        CancellationToken cancellationToken)
    {
        foreach (var kind in (kinds is { Count: > 0 } ? kinds : LegalCatalog.Kinds).Distinct().Where(LegalCatalog.Kinds.Contains))
        {
            var owner = await OwnerInForceAsync(tenantId, kind, cancellationToken);
            var accepted = await repository.AcceptedVersionsAsync(userId, owner, cancellationToken);
            var current = (await repository.LatestVersionAsync(owner, kind, cancellationToken))?.Version ?? 0;
            if (accepted.TryGetValue(kind, out var version) && version >= current) continue;
            await repository.AddAcceptanceAsync(new LegalAcceptanceEntity
            {
                UserId = userId,
                TenantId = owner,
                Kind = kind,
                Version = current,
                AcceptedAt = Now
            }, cancellationToken);
        }
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The tenant when it published its own version of the document, otherwise null (the platform's).</summary>
    private async Task<Guid?> OwnerInForceAsync(Guid? tenantId, LegalDocumentKind kind, CancellationToken cancellationToken) =>
        tenantId is Guid tenant && await repository.LatestVersionAsync(tenant, kind, cancellationToken) is not null ? tenant : null;

    /// <summary>The documents' owner for an admin scope; an error when the tenant scope has no current tenant.</summary>
    private AppError? OwnerOf(LegalDocumentScope scope, out Guid? owner)
    {
        owner = null;
        if (scope == LegalDocumentScope.Platform) return null;
        if (currentUser.TenantId is not Guid tenant) return LegalErrors.NoTenant;
        owner = tenant;
        return null;
    }

    private async Task<LegalDocumentAdminResponse> AdminViewAsync(LegalDocumentScope scope, Guid? owner, LegalDocumentKind kind,
        CancellationToken cancellationToken)
    {
        var latest = await repository.LatestVersionAsync(owner, kind, cancellationToken);
        // A tenant without its own document sees the platform's texts, which its drafts start from.
        var shown = latest ?? (owner is null ? null : await repository.LatestVersionAsync(null, kind, cancellationToken));
        var texts = shown is null ? [] : await repository.ListTextsAsync(shown.Id, cancellationToken);
        var drafts = await repository.ListDraftsAsync(owner, kind, cancellationToken);
        var people = await users.UserEmailsAsync(drafts.Select(draft => draft.UpdatedByUserId).OfType<Guid>().Distinct().ToArray(),
            cancellationToken);
        var languages = EmailTemplateCatalog.Languages.Select(language =>
        {
            var published = Published(texts, kind, language);
            var draft = drafts.FirstOrDefault(item => item.Language == language);
            return new LegalLanguageResponse(language, draft?.Title ?? published.Title, draft?.Body ?? published.Body, draft is not null,
                draft?.UpdatedAt, draft?.UpdatedByUserId is Guid by && people.TryGetValue(by, out var email) ? email : null,
                published.Title);
        }).ToArray();
        return new(kind, latest?.Version ?? 0, latest?.PublishedAt, await repository.RequiredVersionAsync(owner, kind, cancellationToken),
            languages, scope, owner, owner is not null && latest is not null);
    }

    private static LegalText Published(IReadOnlyList<LegalDocumentTextEntity> texts, LegalDocumentKind kind, string language) =>
        texts.FirstOrDefault(item => item.Language == language) is { } text ? new(text.Title, text.Body) : LegalCatalog.BuiltIn(kind, language);

    private bool CanManage => currentUser.Permissions.Contains(Permissions.Legal.Manage, StringComparer.Ordinal);

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;
}
