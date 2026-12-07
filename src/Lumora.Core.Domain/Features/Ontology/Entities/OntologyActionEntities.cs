using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

// An action waiting for a person: proposed by an agent, or requested for an approver. It pins the pack version it
// was validated against; Parameters holds the submitted values (no secrets: action parameters are ontology values).
public class OntologyActionProposalEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid PackId { get; set; }
    public Guid VersionId { get; set; }
    public string ActionType { get; set; } = string.Empty;
    public JsonDocument Parameters { get; set; } = JsonDocument.Parse("{}");
    // A one-line description for cards and lists, for example "Submit estimate: P-104 · Station roof".
    public string Summary { get; set; } = string.Empty;
    public OntologyActionConfirmation Confirmation { get; set; }
    public OntologyActionProposalStatus Status { get; set; } = OntologyActionProposalStatus.Pending;
    public Guid RequestedByUserId { get; set; }
    public Guid? AgentId { get; set; }
    public Guid? RunId { get; set; }
    public Guid? SessionId { get; set; }
    public Guid? DecidedByUserId { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? FailureMessage { get; set; }
    public Guid? ActionLogId { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

// Append-only record of an applied action or of its revert. Edits lists each affected object with its values
// before and after (only the touched properties), which is what revert restores.
public class OntologyActionLogEntryEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid PackId { get; set; }
    public Guid VersionId { get; set; }
    public string ActionType { get; set; } = string.Empty;
    public OntologyActionLogKind Kind { get; set; } = OntologyActionLogKind.Apply;
    public Guid? RevertsLogId { get; set; }
    public Guid? ProposalId { get; set; }
    public Guid RequestedByUserId { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public Guid? AgentId { get; set; }
    public Guid? RunId { get; set; }
    public JsonDocument Parameters { get; set; } = JsonDocument.Parse("{}");
    public JsonDocument Edits { get; set; } = JsonDocument.Parse("[]");
    public string Summary { get; set; } = string.Empty;
    public string? CorrelationId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

// User edits to an object of a File type: a property patch applied over the indexed row and re-applied after every
// re-index, so the file stays the base and edits win. Orphaned is set when the file no longer has the object.
public class OntologyObjectEditEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid PackId { get; set; }
    public string ObjectType { get; set; } = string.Empty;
    public string PrimaryKey { get; set; } = string.Empty;
    public JsonDocument Properties { get; set; } = JsonDocument.Parse("{}");
    public Guid LastActionLogId { get; set; }
    public bool Orphaned { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
