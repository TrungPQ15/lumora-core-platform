using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Interfaces;

public interface IAiModelDeploymentRepository : IRepository<AiModelDeploymentEntity>
{
    Task<bool> IsInUseAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The deployment with this provider deployment name, for pricing usage of an agent's model.</summary>
    Task<AiModelDeploymentEntity?> GetByDeploymentNameAsync(string deploymentName, CancellationToken cancellationToken);

    /// <summary>Saves one usage record on its own, so a feature can record cost outside its own unit of work.</summary>
    Task AddUsageRecordAsync(AiUsageRecordEntity record, CancellationToken cancellationToken);
    Task<bool> TryDeleteUnusedAsync(Guid id, CancellationToken cancellationToken);
    Task<AiModelDeploymentEntity?> GetEnabledByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AiModelDeploymentEntity>> ListEnabledAsync(
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AiModelDeploymentEntity>> ListForAdminSelectionAsync(
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AiModelDeploymentEntity>> ListByTypeAsync(
        AiModelType type,
        bool enabledOnly = false,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AiModelDeploymentEntity>> ListFilteredAsync(
        AiModelType? type,
        bool? enabledOnly,
        bool? visibleToAdminsOnly,
        CancellationToken cancellationToken = default);

    Task<bool> ExistsByDeploymentNameAsync(
        string deploymentName,
        Guid? exceptId,
        CancellationToken cancellationToken = default);
}
