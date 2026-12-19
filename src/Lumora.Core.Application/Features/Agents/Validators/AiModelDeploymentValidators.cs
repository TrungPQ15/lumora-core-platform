using Lumora.Core.Application.Common;
using System.Linq.Expressions;
using System.Text.Json;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Queries;
using Lumora.Core.Domain.Enums;
using FluentValidation;

namespace Lumora.Core.Application.Features.Agents.Validators;

public sealed class CreateAiModelDeploymentCommandValidator
    : AbstractValidator<CreateAiModelDeploymentCommand>
{
    public CreateAiModelDeploymentCommandValidator()
    {
        RuleFor(command => command.DisplayName).NotEmpty().MaximumLength(200);
        RuleFor(command => command.Type).IsInEnum();
        RuleFor(command => command.ModelName).NotEmpty().MaximumLength(120);
        RuleFor(command => command.DeploymentName)
            .Must(deploymentName => !string.IsNullOrWhiteSpace(deploymentName))
            .WithMessage("DeploymentName is required and must be the exact name of an existing Microsoft Foundry deployment.")
            .WithErrorCode("AI_MODEL_DEPLOYMENT_NAME_INVALID")
            .MaximumLength(120);
        RuleFor(command => command.Metadata)
            .Must(AiModelDeploymentJsonValidation.IsSafe)
            .WithMessage("Metadata must not contain secrets.")
            .WithErrorCode("AI_MODEL_METADATA_SECRET");
        AiModelDeploymentCatalogRules.Apply(this, command => command.Type, command => command.ReasoningEffort,
            command => command.InputUsdPerMillionTokens, command => command.CachedInputUsdPerMillionTokens,
            command => command.OutputUsdPerMillionTokens, command => command.CacheWriteUsdPerMillionTokens,
            command => command.AudioInputUsdPerMillionTokens, command => command.AudioOutputUsdPerMillionTokens);
    }
}

public sealed class UpdateAiModelDeploymentCommandValidator
    : AbstractValidator<UpdateAiModelDeploymentCommand>
{
    public UpdateAiModelDeploymentCommandValidator()
    {
        RuleFor(command => command.Id).NotEmpty();
        RuleFor(command => command.DisplayName).NotEmpty().MaximumLength(200);
        RuleFor(command => command.Type).IsInEnum();
        RuleFor(command => command.ModelName).NotEmpty().MaximumLength(120);
        RuleFor(command => command.DeploymentName)
            .Must(deploymentName => !string.IsNullOrWhiteSpace(deploymentName))
            .WithMessage("DeploymentName is required and must be the exact name of an existing Microsoft Foundry deployment.")
            .WithErrorCode("AI_MODEL_DEPLOYMENT_NAME_INVALID")
            .MaximumLength(120);
        RuleFor(command => command.Metadata)
            .Must(AiModelDeploymentJsonValidation.IsSafe)
            .WithMessage("Metadata must not contain secrets.")
            .WithErrorCode("AI_MODEL_METADATA_SECRET");
        AiModelDeploymentCatalogRules.Apply(this, command => command.Type, command => command.ReasoningEffort,
            command => command.InputUsdPerMillionTokens, command => command.CachedInputUsdPerMillionTokens,
            command => command.OutputUsdPerMillionTokens, command => command.CacheWriteUsdPerMillionTokens,
            command => command.AudioInputUsdPerMillionTokens, command => command.AudioOutputUsdPerMillionTokens);
    }
}

public sealed class EnableAiModelDeploymentCommandValidator
    : AbstractValidator<EnableAiModelDeploymentCommand>
{
    public EnableAiModelDeploymentCommandValidator()
    {
        RuleFor(command => command.Id).NotEmpty();
    }
}

public sealed class DisableAiModelDeploymentCommandValidator
    : AbstractValidator<DisableAiModelDeploymentCommand>
{
    public DisableAiModelDeploymentCommandValidator()
    {
        RuleFor(command => command.Id).NotEmpty();
    }
}

public sealed class GetAiModelDeploymentByIdQueryValidator
    : AbstractValidator<GetAiModelDeploymentByIdQuery>
{
    public GetAiModelDeploymentByIdQueryValidator()
    {
        RuleFor(query => query.Id).NotEmpty();
    }
}

/// <summary>
/// Reasoning effort applies to chat models only. Chat models need an input and an output price so usage cost can be
/// estimated; the cached-input price is optional and never above the input price.
/// </summary>
internal static class AiModelDeploymentCatalogRules
{
    public const decimal MaxUsdPerMillionTokens = 10_000m;

    public static void Apply<T>(AbstractValidator<T> validator,
        Expression<Func<T, AiModelType>> type,
        Expression<Func<T, AiReasoningEffort?>> effort,
        Expression<Func<T, decimal?>> input,
        Expression<Func<T, decimal?>> cached,
        Expression<Func<T, decimal?>> output,
        Expression<Func<T, decimal?>> cacheWrite,
        Expression<Func<T, decimal?>> audioInput,
        Expression<Func<T, decimal?>> audioOutput)
    {
        var typeOf = type.Compile();
        var inputOf = input.Compile();
        validator.RuleFor(effort).IsInEnum();
        // Voice models (Voice Live) may be reasoning models too, such as gpt-5-mini.
        validator.RuleFor(effort).Null()
            .When(command => typeOf(command) is not (AiModelType.Chat or AiModelType.RealtimeAudio))
            .WithMessage("Reasoning effort applies to chat and voice models only.")
            .WithErrorCode("AI_MODEL_REASONING_CHAT_ONLY");
        foreach (var price in new[] { input, cached, output, cacheWrite, audioInput, audioOutput })
            validator.RuleFor(price)
                .InclusiveBetween(0m, MaxUsdPerMillionTokens)
                .WithMessage($"Prices must be between 0 and {MaxUsdPerMillionTokens:0} USD per million tokens.")
            .WithErrorCode("AI_MODEL_PRICE_INVALID")
            .WithValues(("max", MaxUsdPerMillionTokens))
                .PrecisionScale(18, 8, true)
                .When(command => price.Compile()(command) is not null);
        validator.RuleFor(input).NotNull()
            .When(command => typeOf(command) is AiModelType.Chat or AiModelType.RealtimeAudio)
            .WithMessage("Set the input price per million tokens.")
            .WithErrorCode("AI_MODEL_INPUT_PRICE_REQUIRED");
        validator.RuleFor(output).NotNull()
            .When(command => typeOf(command) is AiModelType.Chat or AiModelType.RealtimeAudio)
            .WithMessage("Set the output price per million tokens.")
            .WithErrorCode("AI_MODEL_OUTPUT_PRICE_REQUIRED");
        // A voice conversation is billed for the audio it hears and speaks, so a voice model needs both audio prices.
        validator.RuleFor(audioInput).NotNull().When(command => typeOf(command) == AiModelType.RealtimeAudio)
            .WithMessage("Set the audio input price per million tokens.")
            .WithErrorCode("AI_MODEL_AUDIO_PRICE_REQUIRED");
        validator.RuleFor(audioOutput).NotNull().When(command => typeOf(command) == AiModelType.RealtimeAudio)
            .WithMessage("Set the audio output price per million tokens.")
            .WithErrorCode("AI_MODEL_AUDIO_PRICE_REQUIRED");
        validator.RuleFor(cached)
            .Must((command, value) => value is null || inputOf(command) is not decimal inputPrice || value <= inputPrice)
            .WithMessage("The cached input price cannot be higher than the input price.")
            .WithErrorCode("AI_MODEL_CACHED_PRICE_TOO_HIGH");
    }
}

internal static class AiModelDeploymentJsonValidation
{
    public static bool IsSafe(JsonDocument? document) =>
        document is null || !ContainsForbiddenProperty(document.RootElement);

    private static bool ContainsForbiddenProperty(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                var normalizedName = new string(property.Name
                    .Where(char.IsLetterOrDigit)
                    .ToArray())
                    .ToLowerInvariant();
                if (AiModelDeploymentMetadataKeys.Forbidden.Contains(normalizedName) ||
                    ContainsForbiddenProperty(property.Value))
                {
                    return true;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (ContainsForbiddenProperty(item))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
