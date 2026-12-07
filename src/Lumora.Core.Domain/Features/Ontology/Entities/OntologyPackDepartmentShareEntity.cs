using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

// 2026-11-27: a department an ontology is shared with, and what its people may do. Every current direct member of the
// department has these permissions (people who join gain them, people who leave lose them; sub-departments do not
// count), added to any share of their own.
public class OntologyPackDepartmentShareEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid PackId { get; set; }
    public Guid DepartmentId { get; set; }
    public OntologyPackPermission Permissions { get; set; }
    public Guid? SharedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
