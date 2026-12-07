using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IHelpArticleRepository
{
    Task<IReadOnlyList<HelpArticleEntity>> ListAsync(bool publishedOnly, CancellationToken cancellationToken);
    Task<HelpArticleEntity?> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<HelpArticleEntity?> GetPublishedBySlugAsync(string slug, CancellationToken cancellationToken);
    Task<bool> SlugExistsAsync(string slug, Guid? exceptId, CancellationToken cancellationToken);
    Task AddAsync(HelpArticleEntity article, CancellationToken cancellationToken);
    Task<bool> TryUpdateAsync(HelpArticleEntity article, int expectedVersion, CancellationToken cancellationToken);
    Task<bool> TryDeleteAsync(Guid id, int expectedVersion, CancellationToken cancellationToken);
}
