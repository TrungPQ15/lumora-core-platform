using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public sealed record OntologyPublishedVersionStamp(Guid VersionId, int Number, Guid PackId, DateTime PackUpdatedAt);

public interface IOntologyPackRepository
{
    // The tenant's packs with their versions (no definitions), newest first.
    Task<IReadOnlyList<OntologyPackEntity>> ListAsync(Guid tenantId, CancellationToken cancellationToken);

    // Tracked pack with its versions (no definitions).
    Task<OntologyPackEntity?> GetAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken);

    Task<OntologyPackEntity?> GetByApiNameAsync(Guid tenantId, string apiName, CancellationToken cancellationToken);

    // Phase 23: agents (not archived) that read the pack as their main pack or as an extra pack.
    Task<IReadOnlyList<(Guid Id, string Name)>> ListAgentsUsingAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken);

    // Tracked version, optionally with its definitions.
    Task<OntologyPackVersionEntity?> GetVersionAsync(
        Guid tenantId, Guid packId, Guid versionId, bool includeDefinitions, CancellationToken cancellationToken);

    // Read-only latest published version with definitions, for the runtime.
    Task<OntologyPackVersionEntity?> GetLatestPublishedAsync(
        Guid tenantId, Guid packId, CancellationToken cancellationToken);

    // The published version the runtime would use (the pinned one, or the latest when versionId is null), without
    // definitions: enough to look the model up in a cache.
    Task<OntologyPublishedVersionStamp?> GetPublishedStampAsync(
        Guid tenantId, Guid packId, Guid? versionId, CancellationToken cancellationToken);

    // Read-only version with definitions and pack, for the runtime.
    Task<OntologyPackVersionEntity?> GetPublishedVersionAsync(
        Guid tenantId, Guid versionId, CancellationToken cancellationToken);

    Task<int> CountDefinitionsAsync(Guid tenantId, Guid versionId, CancellationToken cancellationToken);

    void Add(OntologyPackEntity pack);

    void AddVersion(OntologyPackVersionEntity version);

    void AddDefinition(OntologyDefinitionEntity definition);

    void RemoveDefinition(OntologyDefinitionEntity definition);

    void RemoveVersion(OntologyPackVersionEntity version);

    // Phase 13: shares. The share of one person (tracked), every share of the pack with the person's name, the packs shared
    // with a person, and tenant members who could be added (active, not the owner, not already shared with).
    Task<OntologyPackShareEntity?> GetShareAsync(Guid tenantId, Guid packId, Guid userId, CancellationToken cancellationToken);

    Task<IReadOnlyList<OntologyPackShareReadModel>> ListSharesAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken);

    // 2026-11-27: sharing with departments. The permissions the person holds through departments they belong to directly.
    Task<Enums.OntologyPackPermission> GetDepartmentPermissionsAsync(Guid tenantId, Guid packId, Guid userId, CancellationToken cancellationToken);

    Task<OntologyPackDepartmentShareEntity?> GetDepartmentShareAsync(Guid tenantId, Guid packId, Guid departmentId, CancellationToken cancellationToken);

    Task<IReadOnlyList<OntologyPackDepartmentShareReadModel>> ListDepartmentSharesAsync(Guid tenantId, IReadOnlyCollection<Guid> packIds,
        CancellationToken cancellationToken);

    // Departments of the tenant the pack is not yet shared with.
    Task<IReadOnlyList<OntologyPackDepartmentReadModel>> ListDepartmentCandidatesAsync(Guid tenantId, Guid packId, string? searchTerm,
        int limit, CancellationToken cancellationToken);

    Task<OntologyPackDepartmentReadModel?> GetDepartmentAsync(Guid tenantId, Guid departmentId, CancellationToken cancellationToken);

    void AddDepartmentShare(OntologyPackDepartmentShareEntity share);

    void RemoveDepartmentShare(OntologyPackDepartmentShareEntity share);

    // 2026-11-27: the people each of these packs is shared with, for the list's "Shared with" column (one query).
    Task<IReadOnlyList<OntologyPackSharedPersonReadModel>> ListSharedPeopleAsync(Guid tenantId, IReadOnlyCollection<Guid> packIds,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<OntologyPackEntity>> ListSharedWithAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    Task<IReadOnlyList<OntologyPackUserReadModel>> ListShareCandidatesAsync(
        Guid tenantId, Guid packId, Guid ownerUserId, string? searchTerm, int limit, CancellationToken cancellationToken);

    Task<OntologyPackUserReadModel?> GetActiveMemberAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    void AddShare(OntologyPackShareEntity share);

    void RemoveShare(OntologyPackShareEntity share);

    // Returns false when a unique constraint rejected the change (duplicate API name or a second draft).
    Task<bool> SaveChangesAsync(CancellationToken cancellationToken);
}

public sealed record OntologyPackUserReadModel(Guid UserId, string Email, string? FullName);

public sealed record OntologyPackDepartmentReadModel(Guid DepartmentId, string Name, int MemberCount);

public sealed record OntologyPackDepartmentShareReadModel(Guid PackId, Guid DepartmentId, string Name, int MemberCount,
    Enums.OntologyPackPermission Permissions, DateTime UpdatedAt);

public sealed record OntologyPackSharedPersonReadModel(Guid PackId, Guid UserId, string Email, string? FullName, string? AvatarBlobName);

public sealed record OntologyPackShareReadModel(Guid UserId, string Email, string? FullName, Enums.OntologyPackPermission Permissions,
    DateTime UpdatedAt);
