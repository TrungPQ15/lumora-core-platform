namespace Lumora.Core.Application.Features.Agents.Contracts;

public sealed record AgentKnowledgeStoreProvisioningRequest(
    Guid AgentId,
    string Provider);

public sealed record AgentKnowledgeStoreProvisioningResult(
    string Provider,
    string ProviderVectorStoreId);
