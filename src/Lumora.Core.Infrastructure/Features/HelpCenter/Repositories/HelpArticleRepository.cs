using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class HelpArticleRepository(CoreDbContext context) : IHelpArticleRepository
{
    private IQueryable<HelpArticleEntity> Articles => context.Set<HelpArticleEntity>().AsNoTracking();

    public async Task<IReadOnlyList<HelpArticleEntity>> ListAsync(bool publishedOnly,
        CancellationToken cancellationToken) =>
        await Articles.Where(value => !publishedOnly || value.IsPublished)
            .OrderBy(value => value.Category).ThenBy(value => value.SortOrder).ThenBy(value => value.Slug)
            .ToListAsync(cancellationToken);

    public Task<HelpArticleEntity?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        Articles.SingleOrDefaultAsync(value => value.Id == id, cancellationToken);

    public Task<HelpArticleEntity?> GetPublishedBySlugAsync(string slug, CancellationToken cancellationToken) =>
        Articles.SingleOrDefaultAsync(value => value.Slug == slug && value.IsPublished, cancellationToken);

    public Task<bool> SlugExistsAsync(string slug, Guid? exceptId, CancellationToken cancellationToken) =>
        Articles.AnyAsync(value => value.Slug == slug && value.Id != exceptId, cancellationToken);

    public async Task AddAsync(HelpArticleEntity article, CancellationToken cancellationToken)
    {
        await context.Set<HelpArticleEntity>().AddAsync(article, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> TryUpdateAsync(HelpArticleEntity article, int expectedVersion,
        CancellationToken cancellationToken) =>
        await context.Set<HelpArticleEntity>()
            .Where(value => value.Id == article.Id && value.Version == expectedVersion)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(value => value.Category, article.Category)
                .SetProperty(value => value.Slug, article.Slug)
                .SetProperty(value => value.TitleJson, article.TitleJson)
                .SetProperty(value => value.SummaryJson, article.SummaryJson)
                .SetProperty(value => value.BodyJson, article.BodyJson)
                .SetProperty(value => value.SortOrder, article.SortOrder)
                .SetProperty(value => value.IsPublished, article.IsPublished)
                .SetProperty(value => value.PublishedAt, article.PublishedAt)
                .SetProperty(value => value.Version, expectedVersion + 1)
                .SetProperty(value => value.UpdatedAt, article.UpdatedAt)
                .SetProperty(value => value.UpdatedByUserId, article.UpdatedByUserId), cancellationToken) == 1;

    public async Task<bool> TryDeleteAsync(Guid id, int expectedVersion, CancellationToken cancellationToken) =>
        await context.Set<HelpArticleEntity>()
            .Where(value => value.Id == id && value.Version == expectedVersion)
            .ExecuteDeleteAsync(cancellationToken) == 1;
}
