using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Agents.Errors;

public static class AgentErrors
{
    public static readonly AppError DeletionStarted = new(
        "AGENT_DELETION_STARTED", "Agent resource deletion has started. Retry deletion; this agent can no longer be restored.",
        ErrorType.Conflict);
    public static readonly AppError RetainedHistory = new(
        "AGENT_RETAINED_HISTORY", "This agent has retained chat or usage history. Archive it instead of deleting it.",
        ErrorType.Conflict);
    public static readonly AppError NotFound = new("AGENT_NOT_FOUND", "Agent was not found.", ErrorType.NotFound);
    public static readonly AppError NameRequired = new("AGENT_NAME_REQUIRED", "Agent name is required.", ErrorType.Validation);
    public static readonly AppError CategoryNotFound = new("AGENT_CATEGORY_NOT_FOUND", "Choose one of this workspace's agent categories.", ErrorType.Validation);
    public static readonly AppError FunctionNotAllowed = new("AGENT_FUNCTION_NOT_ALLOWED", "One of the selected function tools is not offered to this workspace's agents.", ErrorType.Validation);
    public static readonly AppError NameAlreadyExists = new("AGENT_NAME_ALREADY_EXISTS", "An agent with this name already exists in the tenant.", ErrorType.Conflict);
    public static readonly AppError InvalidState = new("AGENT_INVALID_STATE", "The agent cannot be changed in its current state.", ErrorType.Conflict);
    public static readonly AppError DefaultModelRequired = new("AGENT_DEFAULT_MODEL_REQUIRED", "Select one or more enabled Chat deployments and choose exactly one default model.", ErrorType.Validation);
    public static readonly AppError ModelDeploymentNotFound = new("AGENT_MODEL_DEPLOYMENT_NOT_FOUND", "The selected model deployment was not found.", ErrorType.NotFound);
    public static readonly AppError ModelDeploymentDisabled = new("AGENT_MODEL_DEPLOYMENT_DISABLED", "The selected model deployment is disabled.", ErrorType.Validation);
    public static readonly AppError ChatModelRequired = new("AGENT_CHAT_MODEL_REQUIRED", "The selected model deployment must support chat.", ErrorType.Validation);
    public static readonly AppError ModelDeploymentNotVisible = new("AGENT_MODEL_DEPLOYMENT_NOT_VISIBLE", "The selected model deployment is not available for Agent configuration.", ErrorType.Validation);
    public static readonly AppError ModelDeploymentNameRequired = new("AGENT_MODEL_DEPLOYMENT_NAME_REQUIRED", "The selected model deployment has no deployment name.", ErrorType.Validation);
    public static readonly AppError TemperatureNotSupported = new("AGENT_TEMPERATURE_NOT_SUPPORTED", "The selected model deployment does not support a custom temperature.", ErrorType.Validation);
    public static readonly AppError UnsupportedModelProvider = new("AGENT_UNSUPPORTED_MODEL_PROVIDER", "Only Microsoft Foundry model deployments can be used by the configured Agent runtime.", ErrorType.Validation);
    public static readonly AppError TenantContextRequired = new("AGENT_TENANT_CONTEXT_REQUIRED", "A tenant claim is required.", ErrorType.Unauthorized);
    public static readonly AppError UserContextRequired = new("AGENT_USER_CONTEXT_REQUIRED", "An authenticated user is required.", ErrorType.Unauthorized);
    public static readonly AppError TenantMembershipRequired = new("AGENT_TENANT_MEMBERSHIP_REQUIRED", "The user is not an active member of this tenant.", ErrorType.Forbidden);
    public static readonly AppError DeletionCleanupFailed = new("AGENT_DELETION_CLEANUP_FAILED", "Some agent files or conversations could not be deleted. The agent is archived; retry the deletion.", ErrorType.Failure);
}

// 2026-11-27: a plugin picked with "@" that is not one of the agent's, or that the person has not signed in to.
public static class AgentPickedPluginErrors
{
    public static readonly AppError NotReady = new("AGENT_PICKED_PLUGIN_NOT_READY",
        "A picked plugin is not available to you: connect it or turn it on under Settings › Plugins first.", ErrorType.Validation);
}
