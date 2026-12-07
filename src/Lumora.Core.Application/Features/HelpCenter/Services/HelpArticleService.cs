using System.Globalization;
using System.Text;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.HelpCenter.Contracts;
using Lumora.Core.Application.Features.HelpCenter.Errors;
using Lumora.Core.Application.Features.HelpCenter.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.HelpCenter.Services;

public sealed class HelpArticleService(IHelpArticleRepository repository, HelpCenterAccess access)
    : IHelpArticleService
{
    private const int MaximumSearchLength = 100;
    private const int RelatedCount = 3;

    public async Task<Result<IReadOnlyList<HelpArticleSummaryResponse>>> ListAsync(HelpArticleListQuery query,
        CancellationToken cancellationToken)
    {
        if (await access.ResolveAsync(cancellationToken) is null)
            return Result<IReadOnlyList<HelpArticleSummaryResponse>>.Failure(HelpCenterErrors.AccessDenied);
        var locale = HelpLocalizedText.NormalizeLocale(query.Locale);
        var terms = Fold(query.Search ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (string.Join(' ', terms).Length > MaximumSearchLength) terms = terms.Take(10).ToArray();

        // The catalog is small (dozens of articles), so locale fallback and accent-insensitive search run here.
        var articles = await repository.ListAsync(true, cancellationToken);
        var result = articles
            .Where(article => query.Category is null || article.Category == query.Category)
            .Where(article => terms.Length == 0 || Matches(article, locale, terms))
            .Select(article => Summary(article, locale))
            .ToList();
        return Result<IReadOnlyList<HelpArticleSummaryResponse>>.Success(result);
    }

    public async Task<Result<HelpArticleResponse>> GetAsync(string slug, string? locale,
        CancellationToken cancellationToken)
    {
        if (await access.ResolveAsync(cancellationToken) is null)
            return Result<HelpArticleResponse>.Failure(HelpCenterErrors.AccessDenied);
        var article = await repository.GetPublishedBySlugAsync(slug.Trim().ToLowerInvariant(), cancellationToken);
        if (article is null) return Result<HelpArticleResponse>.Failure(HelpCenterErrors.ArticleNotFound);

        var language = HelpLocalizedText.NormalizeLocale(locale);
        var body = HelpLocalizedText.Read(article.BodyJson);
        var related = (await repository.ListAsync(true, cancellationToken))
            .Where(other => other.Category == article.Category && other.Id != article.Id)
            .Take(RelatedCount).Select(other => Summary(other, language)).ToList();
        var summary = Summary(article, language);
        return Result<HelpArticleResponse>.Success(new(article.Id, article.Category, article.Slug, summary.Title,
            summary.Summary, HelpLocalizedText.Pick(body, language), HelpLocalizedText.PickedLocale(body, language),
            article.UpdatedAt, related));
    }

    private static HelpArticleSummaryResponse Summary(HelpArticleEntity article, string locale) => new(
        article.Id, article.Category, article.Slug,
        HelpLocalizedText.Pick(HelpLocalizedText.Read(article.TitleJson), locale),
        HelpLocalizedText.Pick(HelpLocalizedText.Read(article.SummaryJson), locale), article.UpdatedAt);

    private static bool Matches(HelpArticleEntity article, string locale, string[] terms)
    {
        var text = Fold(string.Join(' ', new[] { article.TitleJson, article.SummaryJson, article.BodyJson }
            .Select(HelpLocalizedText.Read)
            .SelectMany(values => new[] { HelpLocalizedText.Pick(values, locale), values.GetValueOrDefault("en") })));
        return terms.All(text.Contains);
    }

    /// <summary>Lower-case text without accents, so "hoc phi" finds "học phí".</summary>
    internal static string Fold(string value)
    {
        var decomposed = value.Replace('đ', 'd').Replace('Đ', 'D').Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(char.ToLowerInvariant(character));
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }
}
