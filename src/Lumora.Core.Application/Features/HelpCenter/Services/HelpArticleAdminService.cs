using FluentValidation;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.HelpCenter.Contracts;
using Lumora.Core.Application.Features.HelpCenter.Errors;
using Lumora.Core.Application.Features.HelpCenter.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Features.HelpCenter;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.HelpCenter.Services;

public sealed class HelpArticleAdminService(
    IHelpArticleRepository repository, HelpCenterAccess access, ICurrentUser currentUser,
    IAdminActionAuditor auditor, IValidator<SaveHelpArticleRequest> validator, TimeProvider timeProvider)
    : IHelpArticleAdminService
{
    public async Task<Result<IReadOnlyList<HelpArticleAdminSummaryResponse>>> ListAsync(
        CancellationToken cancellationToken)
    {
        if (await access.ResolveAsync(cancellationToken) is null)
            return Result<IReadOnlyList<HelpArticleAdminSummaryResponse>>.Failure(HelpCenterErrors.AccessDenied);
        var articles = await repository.ListAsync(false, cancellationToken);
        return Result<IReadOnlyList<HelpArticleAdminSummaryResponse>>.Success(articles.Select(article =>
        {
            var title = HelpLocalizedText.Read(article.TitleJson);
            return new HelpArticleAdminSummaryResponse(article.Id, article.Category, article.Slug,
                HelpLocalizedText.Pick(title, "vi"), article.SortOrder, article.IsPublished, article.Version,
                article.UpdatedAt, Missing(article));
        }).ToList());
    }

    public async Task<Result<HelpArticleAdminResponse>> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await access.ResolveAsync(cancellationToken) is null)
            return Result<HelpArticleAdminResponse>.Failure(HelpCenterErrors.AccessDenied);
        return await repository.GetAsync(id, cancellationToken) is { } article
            ? Result<HelpArticleAdminResponse>.Success(ToResponse(article))
            : Result<HelpArticleAdminResponse>.Failure(HelpCenterErrors.ArticleNotFound);
    }

    public async Task<Result<HelpArticleAdminResponse>> CreateAsync(SaveHelpArticleRequest request,
        CancellationToken cancellationToken)
    {
        var error = await CheckAsync(request, null, cancellationToken);
        if (error is not null) return Result<HelpArticleAdminResponse>.Failure(error);
        var now = timeProvider.GetUtcNow();
        var article = new HelpArticleEntity { CreatedAt = now };
        Apply(article, request, now);
        await repository.AddAsync(article, cancellationToken);
        await auditor.RecordAsync(AuditActions.HelpArticleCreated, AuditEntityTypes.HelpArticle, article.Id,
            new { article.Slug, article.Category, article.IsPublished }, cancellationToken);
        return Result<HelpArticleAdminResponse>.Success(ToResponse(article));
    }

    public async Task<Result<HelpArticleAdminResponse>> UpdateAsync(Guid id, SaveHelpArticleRequest request,
        CancellationToken cancellationToken)
    {
        var error = await CheckAsync(request, id, cancellationToken);
        if (error is not null) return Result<HelpArticleAdminResponse>.Failure(error);
        var article = await repository.GetAsync(id, cancellationToken);
        if (article is null) return Result<HelpArticleAdminResponse>.Failure(HelpCenterErrors.ArticleNotFound);
        if (article.Version != request.Version)
            return Result<HelpArticleAdminResponse>.Failure(HelpCenterErrors.VersionConflict);
        Apply(article, request, timeProvider.GetUtcNow());
        if (!await repository.TryUpdateAsync(article, request.Version, cancellationToken))
            return Result<HelpArticleAdminResponse>.Failure(HelpCenterErrors.VersionConflict);
        article.Version = request.Version + 1;
        await auditor.RecordAsync(AuditActions.HelpArticleUpdated, AuditEntityTypes.HelpArticle, article.Id,
            new { article.Slug, article.Category, article.IsPublished, article.Version }, cancellationToken);
        return Result<HelpArticleAdminResponse>.Success(ToResponse(article));
    }

    public async Task<Result> DeleteAsync(Guid id, int version, CancellationToken cancellationToken)
    {
        if (!auditor.CanAudit || await access.ResolveAsync(cancellationToken) is null)
            return Result.Failure(HelpCenterErrors.AccessDenied);
        var article = await repository.GetAsync(id, cancellationToken);
        if (article is null) return Result.Failure(HelpCenterErrors.ArticleNotFound);
        if (!await repository.TryDeleteAsync(id, version, cancellationToken))
            return Result.Failure(HelpCenterErrors.VersionConflict);
        await auditor.RecordAsync(AuditActions.HelpArticleDeleted, AuditEntityTypes.HelpArticle, id,
            new { article.Slug }, cancellationToken);
        return Result.Success();
    }

    private async Task<AppError?> CheckAsync(SaveHelpArticleRequest request, Guid? id,
        CancellationToken cancellationToken)
    {
        if (!auditor.CanAudit || await access.ResolveAsync(cancellationToken) is null)
            return HelpCenterErrors.AccessDenied;
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid) return HelpCenterAccess.Invalid(validation);
        if (request.IsPublished && HelpCenterRules.RequiredLocales.Any(locale =>
                new[] { request.Title, request.Summary, request.Body }.Any(field =>
                    field?.TryGetValue(locale, out var text) != true || string.IsNullOrWhiteSpace(text))))
            return HelpCenterErrors.PublishIncomplete;
        return await repository.SlugExistsAsync(request.Slug, id, cancellationToken)
            ? HelpCenterErrors.SlugTaken
            : null;
    }

    private void Apply(HelpArticleEntity article, SaveHelpArticleRequest request, DateTimeOffset now)
    {
        if (request.IsPublished && !article.IsPublished) article.PublishedAt = now;
        article.Category = request.Category;
        article.Slug = request.Slug;
        article.TitleJson = HelpLocalizedText.Write(request.Title);
        article.SummaryJson = HelpLocalizedText.Write(request.Summary);
        article.BodyJson = HelpLocalizedText.Write(request.Body);
        article.SortOrder = request.SortOrder;
        article.IsPublished = request.IsPublished;
        article.UpdatedAt = now;
        article.UpdatedByUserId = currentUser.UserId;
    }

    private static IReadOnlyList<string> Missing(HelpArticleEntity article) => HelpLocalizedText.MissingLocales(
        HelpLocalizedText.Read(article.TitleJson), HelpLocalizedText.Read(article.SummaryJson),
        HelpLocalizedText.Read(article.BodyJson));

    private static HelpArticleAdminResponse ToResponse(HelpArticleEntity article) => new(
        article.Id, article.Category, article.Slug, HelpLocalizedText.Read(article.TitleJson),
        HelpLocalizedText.Read(article.SummaryJson), HelpLocalizedText.Read(article.BodyJson), article.SortOrder,
        article.IsPublished, article.Version, article.UpdatedAt, Missing(article));
}
