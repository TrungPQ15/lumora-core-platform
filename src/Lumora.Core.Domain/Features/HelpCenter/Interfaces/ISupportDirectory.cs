using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Interfaces;

/// <summary>An active member of a workspace who can be told about or own a support request.</summary>
public sealed record SupportPerson(Guid UserId, string Email, string? FullName, string? AvatarBlobName = null);

public sealed record SupportDepartment(Guid Id, string Name);

/// <summary>Who handles support in a workspace: people by permission, departments and their members, and routing rules.</summary>
public interface ISupportDirectory
{
    /// <summary>Active members of the workspace whose roles grant the permission.</summary>
    Task<IReadOnlyList<SupportPerson>> ListWithPermissionAsync(Guid tenantId, string permissionCode, CancellationToken cancellationToken);

    /// <summary>Active members of the workspace in the department.</summary>
    Task<IReadOnlyList<SupportPerson>> ListDepartmentMembersAsync(Guid tenantId, Guid departmentId, CancellationToken cancellationToken);

    Task<IReadOnlyList<SupportDepartment>> ListDepartmentsAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>The department the person belongs to in the workspace (one at most).</summary>
    Task<Guid?> DepartmentOfAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    Task<IReadOnlyList<SupportRoutingRuleEntity>> ListRulesAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Replaces the workspace's rules (tracked; the caller saves).</summary>
    Task ReplaceRulesAsync(Guid tenantId, IReadOnlyList<SupportRoutingRuleEntity> rules, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
