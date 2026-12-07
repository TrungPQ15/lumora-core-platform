using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

public class AgentMemberEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid AgentId { get; set; }
    public Guid UserId { get; set; }
    // 2026-11-27: separate permissions (they replaced the Use / Manage / Owner role).
    public AgentPermission Permissions { get; set; } = AgentPermission.Use;
    public Guid? InvitedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
