using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

/// <summary>A published version with automations: the latest of a pack that is not archived.</summary>
public sealed record OntologyAutomatedVersion(OntologyPackEntity Pack, OntologyPackVersionEntity Version);

public interface IOntologyAutomationRepository
{
    void Add(OntologyAutomationRunEntity run);

    // Adds a scheduled run; false when another worker already added the run for that time.
    Task<bool> TryAddScheduledAsync(OntologyAutomationRunEntity run, CancellationToken cancellationToken);

    Task<DateTime?> LastScheduledForAsync(Guid packId, string automationApiName, CancellationToken cancellationToken);

    // The latest published version of every active pack whose version defines automations.
    Task<IReadOnlyList<OntologyAutomatedVersion>> ListAutomatedVersionsAsync(CancellationToken cancellationToken);

    // The latest published version of every active pack whose version has a definition of the kind.
    Task<IReadOnlyList<OntologyAutomatedVersion>> ListLatestVersionsWithAsync(Enums.OntologyDefinitionKind kind, CancellationToken cancellationToken);

    // Claims the oldest due run (queued, or running with an expired lease); tracked; null when none.
    Task<OntologyAutomationRunEntity?> ClaimNextAsync(string owner, DateTime now, TimeSpan lease, CancellationToken cancellationToken);

    Task<IReadOnlyList<OntologyAutomationRunEntity>> ListAsync(
        Guid tenantId, Guid packId, Guid? before, int limit, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}

public interface IOntologyIntegrationRepository
{
    Task<IReadOnlyList<OntologyOutboundHostEntity>> ListHostsAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<bool> IsHostAllowedAsync(Guid tenantId, string host, CancellationToken cancellationToken);
    Task<OntologyOutboundHostEntity?> GetHostAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<OntologyWebhookEntity>> ListWebhooksAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<OntologyWebhookEntity?> GetWebhookAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
    Task<OntologyWebhookEntity?> GetWebhookByNameAsync(Guid tenantId, string name, CancellationToken cancellationToken);

    Task<IReadOnlyList<OntologyConnectorEntity>> ListConnectorsAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<OntologyConnectorEntity?> GetConnectorAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
    Task<OntologyConnectorEntity?> GetConnectorByNameAsync(Guid tenantId, string name, CancellationToken cancellationToken);

    Task<IReadOnlyList<OntologyConnectorSyncEntity>> ListSyncsAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken);
    Task<OntologyConnectorSyncEntity?> GetSyncAsync(Guid tenantId, Guid packId, string objectType, CancellationToken cancellationToken);
    // Claims the oldest queued sync (or one whose run stalled before staleBefore); tracked; null when none.
    Task<OntologyConnectorSyncEntity?> ClaimNextSyncAsync(DateTime now, DateTime staleBefore, CancellationToken cancellationToken);
    // Syncs last finished before the given time (for the periodic refresh).
    Task<IReadOnlyList<OntologyConnectorSyncEntity>> ListStaleSyncsAsync(DateTime syncedBefore, int limit, CancellationToken cancellationToken);

    void Add(object entity);
    void Remove(object entity);
    Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken);
}

public interface IAgentEvaluationRepository
{
    Task<IReadOnlyList<AgentEvaluationSuiteEntity>> ListSuitesAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);
    // Tracked, with its cases.
    Task<AgentEvaluationSuiteEntity?> GetSuiteAsync(Guid tenantId, Guid agentId, Guid suiteId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AgentEvaluationRunEntity>> ListRunsAsync(Guid tenantId, Guid suiteId, int limit, CancellationToken cancellationToken);
    // With results.
    Task<AgentEvaluationRunEntity?> GetRunAsync(Guid tenantId, Guid runId, CancellationToken cancellationToken);
    Task<AgentEvaluationRunEntity?> ClaimNextRunAsync(string owner, DateTime now, TimeSpan lease, CancellationToken cancellationToken);

    // Tracked, with cases: suites that have a schedule and are not archived.
    Task<IReadOnlyList<AgentEvaluationSuiteEntity>> ListScheduledSuitesAsync(CancellationToken cancellationToken);

    // A direct-chat run of the user with the agent: its question and the functions it called; null when not found.
    // Inputs: the input values of the run's chat session (Phase 16), so a promoted case runs with them.
    Task<(string Question, IReadOnlyList<string> Functions, System.Text.Json.JsonDocument? Inputs)?> GetChatRunSourceAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid runId, CancellationToken cancellationToken);
    void Add(object entity);
    void Remove(object entity);
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
