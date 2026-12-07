using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

/// <summary>
/// Atomic updates of an account's usage windows. Each call commits on its own and leaves the caller's unit of work
/// untouched, so a chat that fails later does not roll the window back and parallel chats cannot open two sessions.
/// </summary>
public interface IUsageWindowRepository
{
    Task<UsageWindowEntity?> GetAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Starts the weekly anchor if missing and a new session when none is open; returns the windows.</summary>
    Task<UsageWindowEntity> OpenWindowsAsync(Guid userId, DateTime now, TimeSpan sessionLength,
        CancellationToken cancellationToken);

    /// <summary>The estimated model cost (USD) of the account's usage since <paramref name="since"/>, across tenants.</summary>
    Task<decimal> SumCostSinceAsync(Guid userId, DateTime since, CancellationToken cancellationToken);
}
