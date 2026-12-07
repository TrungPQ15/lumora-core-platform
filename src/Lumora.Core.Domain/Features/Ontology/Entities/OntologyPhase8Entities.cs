using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

// One run of a pack automation (Phase 8, P8-D5). Event triggers add Queued runs in the same transaction as the action
// that fired them (an outbox), schedules add one per due time; the API's worker claims a run with a lease and records
// the outcome. The run works for PrincipalUserId (who published the version), re-checked before it runs.
public class OntologyAutomationRunEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid PackId { get; set; }
    public Guid VersionId { get; set; }
    public string AutomationApiName { get; set; } = string.Empty;
    public OntologyAutomationTriggerKind TriggerKind { get; set; }
    public OntologyAutomationEffectKind EffectKind { get; set; }
    public OntologyAutomationRunStatus Status { get; set; } = OntologyAutomationRunStatus.Queued;
    public Guid PrincipalUserId { get; set; }
    // The object and action log entry that triggered it (event triggers).
    public string? ObjectType { get; set; }
    public string? ObjectKey { get; set; }
    public Guid? TriggerLogId { get; set; }
    // The due time of a scheduled run; unique per automation, so two workers never add the same run.
    public DateTime? ScheduledFor { get; set; }
    // Automations that run actions can trigger others; the chain stops at a depth limit.
    public int Depth { get; set; }
    public int Attempts { get; set; }
    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;
    public string? LeaseOwner { get; set; }
    public DateTime? LeaseExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    // The action log entry the effect wrote (RunAction), or the webhook's HTTP status.
    public Guid? ResultLogId { get; set; }
    public int? ResponseStatus { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
}

// A host the tenant allows outbound calls to (webhooks and connectors). Only HTTPS, except loopback hosts for local
// development; a call to any other host is refused before it is made.
public class OntologyOutboundHostEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public string Host { get; set; } = string.Empty;
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

// A webhook automations may call by name. The signing secret is stored protected (ASP.NET Data Protection) and shown
// once, when the webhook is created.
public class OntologyWebhookEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string ProtectedSecret { get; set; } = string.Empty;
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DisabledAt { get; set; }
}

// A registered REST service External object types read from (P8-D7, read-only). The credential is a configuration key
// (Key Vault in Azure); its value is never stored in the database or a pack.
public class OntologyConnectorEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string? Description { get; set; }
    // The request header the credential goes in (default Authorization) and the configuration key holding its value.
    public string? CredentialHeader { get; set; }
    public string? CredentialReference { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DisabledAt { get; set; }
}

// The sync state of one External object type of a pack: queued on publish, on request or on a timer, run by the worker.
public class OntologyConnectorSyncEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid PackId { get; set; }
    public string ObjectType { get; set; } = string.Empty;
    public OntologySourceFileStatus Status { get; set; } = OntologySourceFileStatus.Queued;
    public Guid? SyncedVersionId { get; set; }
    public int ObjectCount { get; set; }
    public int ErrorCount { get; set; }
    public string? ErrorMessage { get; set; }
    public Guid RequestedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? SyncedAt { get; set; }
}
