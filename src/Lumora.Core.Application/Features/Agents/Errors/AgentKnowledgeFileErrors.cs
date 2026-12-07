using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Agents.Errors;

public static class AgentKnowledgeFileErrors
{
    public static readonly AppError AgentNotFound = new(
        "AGENT_KNOWLEDGE_FILE_AGENT_NOT_FOUND",
        "Agent was not found in the tenant.",
        ErrorType.NotFound);

    public static readonly AppError AgentNotReady = new(
        "AGENT_KNOWLEDGE_FILE_AGENT_NOT_READY",
        "The agent must be provisioned in Microsoft Foundry before adding knowledge files.",
        ErrorType.Conflict);

    public static readonly AppError TenantMembershipRequired = new(
        "AGENT_KNOWLEDGE_FILE_TENANT_MEMBERSHIP_REQUIRED",
        "An active tenant membership is required to upload Agent knowledge files.",
        ErrorType.Forbidden);

    public static readonly AppError InvalidUpload = new(
        "AGENT_KNOWLEDGE_FILE_INVALID_UPLOAD",
        "The knowledge file upload is invalid.",
        ErrorType.Validation);

    public static readonly AppError AlreadyInKnowledge = new(
        "AGENT_KNOWLEDGE_FILE_ALREADY_ADDED",
        "This file is already in the agent's knowledge.",
        ErrorType.Conflict);

    public static readonly AppError UnsupportedKnowledgeType = new(
        "AGENT_KNOWLEDGE_FILE_UNSUPPORTED_TYPE",
        "This type of file cannot be added to an agent's knowledge.",
        ErrorType.Validation);

    public static readonly AppError QueuePublishFailed = new(
        "AGENT_KNOWLEDGE_FILE_QUEUE_PUBLISH_FAILED",
        "The ingestion job was stored but could not be queued.",
        ErrorType.Failure);

    public static readonly AppError KnowledgeFileNotFound = new(
        "AGENT_KNOWLEDGE_FILE_NOT_FOUND",
        "The knowledge file was not found for this agent.",
        ErrorType.NotFound);

    public static readonly AppError IndexingInProgress = new(
        "AGENT_KNOWLEDGE_FILE_INDEXING_IN_PROGRESS",
        "The knowledge file is being indexed. Try again when indexing has finished.",
        ErrorType.Conflict);

    public static readonly AppError ProviderCleanupFailed = new(
        "AGENT_KNOWLEDGE_FILE_PROVIDER_CLEANUP_FAILED",
        "The knowledge file could not be removed from the agent's search index. Nothing was deleted; try again.",
        ErrorType.Failure);
}
