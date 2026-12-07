namespace Lumora.Core.Application.Common.Constants;

public static class ServiceBusQueueNames
{
    public const string AiAgentFileIngest = "ai-agent-file-ingest";
    public const string EmailVerification = "email-verification";
    public const string UserInvitations = "user-invitations";

    // Background work consumed by the API (owner, 2026-11-25: messages instead of polling). Each message only announces work.
    public const string AgentGroupRuns = "agent-group-runs";
    public const string AgentEvaluationRuns = "agent-evaluation-runs";
    public const string OntologySourceIndex = "ontology-source-index";
    public const string OntologyAutomationRuns = "ontology-automation-runs";
    public const string OntologyConnectorSyncs = "ontology-connector-syncs";
    public const string UserInvitationOutbox = "user-invitation-outbox";
    public const string ChatCleanup = "chat-cleanup";
    // Permanent deletions (deletion and retention, 2026-11-26).
    public const string DataPurge = "data-purge";
    // Email campaigns being sent, or scheduled (2026-11-28).
    public const string EmailCampaigns = "email-campaigns";
    // Agent replies to customers on messaging channels (2026-12-07).
    public const string ChannelReplies = "channel-replies";
}