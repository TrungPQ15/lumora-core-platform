using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

/// <summary>A learner's support request inside one workspace (tenant).</summary>
public sealed class SupportTicketEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid RequesterUserId { get; set; }
    public string Subject { get; set; } = string.Empty;
    public HelpCategory Category { get; set; }
    public SupportTicketStatus Status { get; set; } = SupportTicketStatus.Open;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset LastMessageAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    // The owner: one person or one department (all its active members), or nobody (every support person is told).
    public Guid? AssigneeUserId { get; set; }
    public Guid? AssigneeDepartmentId { get; set; }
    public DateTimeOffset? AssignedAt { get; set; }
    public Guid? AssignedByUserId { get; set; }
    public UserEntity Requester { get; set; } = null!;
    public UserEntity? AssigneeUser { get; set; }
    public DepartmentEntity? AssigneeDepartment { get; set; }
    public List<SupportTicketMessageEntity> Messages { get; set; } = [];
}
