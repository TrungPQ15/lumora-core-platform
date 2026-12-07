namespace Lumora.Core.Domain.Interfaces;

/// <summary>
/// Lets a product report that a user still has records in its own tables, so Core never deletes
/// that account (deleting an account must never erase business history). Products register one
/// implementation each; checks run inside the delete transaction on the same database context.
/// </summary>
public interface IUserDataReference
{
    Task<bool> HasUserDataAsync(Guid userId, CancellationToken cancellationToken);
}
