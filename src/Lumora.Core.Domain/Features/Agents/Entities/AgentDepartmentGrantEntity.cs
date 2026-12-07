using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

// A department invited to an agent with one role (2026-11-20): every current member of the department has that role,
// people who join the department gain it and people who leave lose it. A person's own invitation can raise it; the
// higher role applies. Only direct members of the department count, not members of its sub-departments.
public class AgentDepartmentGrantEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid AgentId { get; set; }
    public Guid DepartmentId { get; set; }
    // 2026-11-27: separate permissions (they replaced the Use / Manage / Owner role).
    public AgentPermission Permissions { get; set; } = AgentPermission.Use;
    public Guid? InvitedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
