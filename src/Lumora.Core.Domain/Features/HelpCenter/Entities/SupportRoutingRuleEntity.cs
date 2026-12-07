using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

/// <summary>The default owner (a person or a department) of new support requests on one topic in one workspace.</summary>
public sealed class SupportRoutingRuleEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public HelpCategory Category { get; set; }
    public Guid? AssigneeUserId { get; set; }
    public Guid? AssigneeDepartmentId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}
