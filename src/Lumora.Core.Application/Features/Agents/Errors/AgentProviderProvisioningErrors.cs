using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Agents.Errors;

public static class AgentProviderProvisioningErrors
{
    public static readonly AppError UnsupportedProvider = new(
        "AGENT_PROVISIONING_UNSUPPORTED_PROVIDER",
        "The requested Agent provider is not supported.",
        ErrorType.Validation);

    public static readonly AppError ProvisioningFailed = new(
        "AGENT_PROVISIONING_FAILED",
        "Agent provider provisioning failed.",
        ErrorType.Failure);

    public static readonly AppError InvalidConfiguration = new(
        "AGENT_PROVISIONING_INVALID_CONFIGURATION",
        "Microsoft Foundry provisioning configuration is invalid.",
        ErrorType.Failure);
}