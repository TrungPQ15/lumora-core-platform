using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
using FluentValidation;

namespace Lumora.Core.Application.Features.Agents.Validators;

public sealed class ProvisionAgentCommandValidator : AbstractValidator<ProvisionAgentCommand>
{
    public ProvisionAgentCommandValidator()
    {
        RuleFor(command => command.AgentId).NotEmpty();
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.Provider).NotEmpty().MaximumLength(100);
        RuleFor(command => command.Provider)
            .Must(provider => string.Equals(
                provider,
                AgentProviderNames.MicrosoftFoundry,
                StringComparison.Ordinal))
            .WithMessage("The provider is not supported.")
            .WithErrorCode("AGENT_PROVIDER_UNSUPPORTED");
        RuleFor(command => command.InteractionMode)
            .IsInEnum()
            .When(command => command.InteractionMode.HasValue);
        RuleFor(command => command.ProviderAgentName)
            .MaximumLength(200)
            .Must((command, name) => string.IsNullOrWhiteSpace(name) ||
                                     command.InteractionMode == AgentInteractionMode.Voice)
            .WithMessage("A provider agent name can only be set for voice interaction.")
            .WithErrorCode("AGENT_PROVIDER_NAME_VOICE_ONLY");
        RuleFor(command => command.ProviderAgentName)
            .NotEmpty()
            .When(command => command.InteractionMode == AgentInteractionMode.Voice);
        RuleFor(command => command.ProviderAgentVersion)
            .MaximumLength(64)
            .Must((command, version) => string.IsNullOrWhiteSpace(version) ||
                                       command.InteractionMode == AgentInteractionMode.Voice)
            .WithMessage("A provider agent version can only be set for voice interaction.")
            .WithErrorCode("AGENT_PROVIDER_VERSION_VOICE_ONLY");
        RuleFor(command => command.VoicePrices)
            .Null()
            .When(command => command.InteractionMode != AgentInteractionMode.Voice)
            .WithMessage("Voice prices can only be set for voice interaction.")
            .WithErrorCode("AGENT_VOICE_PRICES_VOICE_ONLY");
        RuleFor(command => command.VoicePrices!)
            .Must(prices => new[] { prices.TextInput, prices.CachedInput, prices.TextOutput, prices.AudioInput, prices.AudioOutput }
                .All(price => price is null || (price >= 0 && price <= 10_000m && decimal.Round(price.Value, 8) == price)))
            .WithMessage("Voice prices must be numbers from 0 to 10,000 USD per million tokens with at most 8 decimals.")
            .WithErrorCode("AGENT_VOICE_PRICES_INVALID")
            .Must(prices => prices.CachedInput is null || prices.TextInput is null || prices.CachedInput <= prices.TextInput)
            .WithMessage("The cached input price cannot be higher than the text input price.")
            .WithErrorCode("AGENT_VOICE_CACHED_PRICE_TOO_HIGH")
            .When(command => command.VoicePrices is not null);
    }
}