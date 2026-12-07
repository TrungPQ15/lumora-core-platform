using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Domain.Constants;

namespace Lumora.Core.Application.Features.Agents.Errors;

public static class AgentConnectorErrors
{
    public static readonly AppError NotFound = new("AGENT_CONNECTOR_NOT_FOUND", "The connector was not found.", ErrorType.NotFound);
    public static readonly AppError NameRequired = new AppError("AGENT_CONNECTOR_NAME_REQUIRED",
        $"Give the connector a name of at most {AgentConnectorLimits.MaxNameLength} characters.", ErrorType.Validation).WithValues(("max", AgentConnectorLimits.MaxNameLength));
    public static readonly AppError InvalidLabel = new("AGENT_CONNECTOR_INVALID_LABEL",
        "The label must start with a lowercase letter and use only lowercase letters, digits and '_' (at most 40).", ErrorType.Validation);
    public static readonly AppError LabelTaken = new("AGENT_CONNECTOR_LABEL_TAKEN",
        "Another connector of this workspace uses this label.", ErrorType.Conflict);
    public static readonly AppError InvalidUrl = new("AGENT_CONNECTOR_INVALID_URL",
        "The server address must be a public https URL of at most 500 characters.", ErrorType.Validation);
    public static readonly AppError DescriptionTooLong = new AppError("AGENT_CONNECTOR_DESCRIPTION_TOO_LONG",
        $"The description can have at most {AgentConnectorLimits.MaxDescriptionLength} characters.", ErrorType.Validation).WithValues(("max", AgentConnectorLimits.MaxDescriptionLength));
    public static readonly AppError TokenTooLong = new AppError("AGENT_CONNECTOR_TOKEN_TOO_LONG",
        $"The access token can have at most {AgentConnectorLimits.MaxTokenLength} characters.", ErrorType.Validation).WithValues(("max", AgentConnectorLimits.MaxTokenLength));
    public static readonly AppError ToolsRequired = new("AGENT_CONNECTOR_TOOLS_REQUIRED",
        "List at most 50 tool names, without spaces.", ErrorType.Validation);
    public static readonly AppError InvalidApprovalMode = new("AGENT_CONNECTOR_INVALID_APPROVAL_MODE",
        "Choose Assisted, Ask every time or Allow all.", ErrorType.Validation);
    public static readonly AppError InvalidDetails = new("AGENT_CONNECTOR_INVALID_DETAILS",
        "The publisher can have at most 100 characters, the category 40, and the icon must be a public https address.", ErrorType.Validation);
    public static readonly AppError InvalidSignIn = new("AGENT_CONNECTOR_INVALID_SIGN_IN",
        "Choose how people sign in; signing in each person needs the server address.", ErrorType.Validation);
    public static readonly AppError SignInUnavailable = new("AGENT_CONNECTOR_SIGN_IN_UNAVAILABLE",
        "Signing each person in needs the API's public address (AgentPlugins:PublicApiBaseUrl or Email:PublicApiBaseUrl).", ErrorType.Validation);
    public static readonly AppError NoSignIn = new("AGENT_CONNECTOR_NO_SIGN_IN",
        "This server offers no OAuth sign-in Lumora can use (MCP authorization with PKCE). Choose Shared instead.", ErrorType.Validation);

    // Phase 22: the platform administrator registers an app at the service and puts it in the server configuration.
    public static AppError NeedsRegisteredApp(string redirectUri) => new AppError("AGENT_CONNECTOR_NEEDS_REGISTERED_APP",
        $"This server does not let Lumora register itself. Register an app at the service with the redirect address {redirectUri}, " +
        "put its client ID and secret in the server configuration (AgentPlugins:Apps:<name>), then choose that sign-in app.",
        ErrorType.Validation).WithValues(("redirectUri", redirectUri));

    public static AppError AppNotConfigured(string name) => new AppError("AGENT_CONNECTOR_APP_NOT_CONFIGURED",
        $"The sign-in app '{name}' is not configured on this server. Set AgentPlugins:Apps:{name}:ClientId and ClientSecret " +
        "(Key Vault, user secrets or environment variables).", ErrorType.Validation).WithValues(("name", name));

    public static readonly AppError TooMany = new AppError("AGENT_CONNECTOR_TOO_MANY",
        $"A workspace can have at most {AgentConnectorLimits.MaxPerTenant} connectors.", ErrorType.Validation).WithValues(("max", AgentConnectorLimits.MaxPerTenant));
}
