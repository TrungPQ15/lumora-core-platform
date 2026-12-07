using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Commands;

public sealed record ProvisionAgentCommand(
    Guid AgentId,
    Guid TenantId,
    string Provider = AgentProviderNames.MicrosoftFoundry,
    bool EnableFileSearch = false,
    AgentInteractionMode? InteractionMode = null,
    string? ProviderAgentName = null,
    string? ProviderAgentVersion = null,
    Contracts.AgentVoicePrices? VoicePrices = null);