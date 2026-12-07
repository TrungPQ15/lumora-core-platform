namespace Lumora.Core.Infrastructure.Constants;

public static class AgentTableNames
{
    public const string Agents = "Agents";
    public const string AgentDeploymentModels = "AgentDeploymentModels";
    public const string AgentKnowledgeFiles = "AgentKnowledgeFiles";
    public const string IngestionJobs = "IngestionJobs";
    public const string AgentProviderBindings = "AgentProviderBindings";
    public const string AgentMembers = "AgentMembers";
    public const string AgentDepartmentGrants = "AgentDepartmentGrants";
    public const string AgentChatSessions = "AgentChatSessions";
    public const string AgentChatMessages = "AgentChatMessages";
    public const string AgentChatAttachments = "AgentChatAttachments";
    public const string AgentRetentionSettings = "AgentRetentionSettings";
    public const string AgentRuns = "AgentRuns";
    public const string AgentEvaluationSuites = "AgentEvaluationSuites";
    public const string AgentEvaluationCases = "AgentEvaluationCases";
    public const string AgentEvaluationRuns = "AgentEvaluationRuns";
    public const string AgentEvaluationResults = "AgentEvaluationResults";
    public const string AgentOntologyFunctions = "AgentOntologyFunctions";
    public const string AgentOntologyPacks = "AgentOntologyPacks";
    public const string TenantAgentCategories = "TenantAgentCategories";
    public const string AgentConnectors = "AgentConnectors";
    public const string AgentMemories = "AgentMemories";
    public const string AgentConnectorToolGrants = "AgentConnectorToolGrants";
    public const string AgentConnectorUserTokens = "AgentConnectorUserTokens";
    public const string AgentSkillFiles = "AgentSkillFiles";
    public const string AgentPersonPlugins = "AgentPersonPlugins";
    public const string AgentPluginCatalog = "AgentPluginCatalog";
    public const string TenantAgentPolicies = "TenantAgentPolicies";
    public const string AgentRunSteps = "AgentRunSteps";
    public const string AiUsageRecords = "AiUsageRecords";
    public const string AiModelDeployments = "AiModelDeployments";
    public const string AgentGroups = "AgentGroups";
    public const string AgentGroupMembers = "AgentGroupMembers";
    public const string AgentGroupConversations = "AgentGroupConversations";
    public const string AgentGroupMessages = "AgentGroupMessages";
    public const string AgentGroupRuns = "AgentGroupRuns";
    public const string AgentGroupParticipants = "AgentGroupParticipants";
    public const string AgentGroupAttachments = "AgentGroupAttachments";
}

public static class AgentConstraintNames
{
    public const string KnowledgeFileVersionPositive = "CK_AgentKnowledgeFiles_FileVersion_Positive";
    public const string IngestionJobAttemptCountNonNegative = "CK_IngestionJobs_AttemptCount_NonNegative";
    public const string UsageRecordSingleSource = "CK_AiUsageRecords_SingleSource";
    public const string RunCountersNonNegative = "CK_AgentRuns_Counters_NonNegative";
    public const string RunInOnePlace = "CK_AgentRuns_InOnePlace";
    public const string RunStepSequencePositive = "CK_AgentRunSteps_Sequence_Positive";
}
public static class AgentFunctionTableNames
{
    public const string AgentFunctionMappings = "AgentFunctionMappings";
}
