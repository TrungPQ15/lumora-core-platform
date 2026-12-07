using FluentValidation;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Queries;
using Lumora.Core.Domain.Constants;
using System.Text.Json;

namespace Lumora.Core.Application.Features.Agents.Validators;

public sealed class CreateAgentCommandValidator : AbstractValidator<CreateAgentCommand>
{
    public CreateAgentCommandValidator()
    {
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.CreatedByUserId).NotEmpty();
        RuleFor(command => command.Visibility).IsInEnum();
        RuleFor(command => command.Name).NotEmpty().MaximumLength(120);
        RuleFor(command => command.Description).MaximumLength(1000);
        RuleFor(command => command.Instructions).MaximumLength(20000);
        RuleFor(command => command.DeploymentModels)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(models => models.Select(model => model.AiModelDeploymentId).Distinct().Count() == models.Count)
            .WithMessage("A model deployment can only be selected once.")
            .WithErrorCode("AGENT_MODEL_DUPLICATE");
        RuleFor(command => command.DeploymentModels)
            .Must(models => models is not null && models.Count(model => model.IsDefault) == 1)
            .WithMessage("Exactly one selected model deployment must be the default.")
            .WithErrorCode("AGENT_DEFAULT_MODEL_ONE");
        RuleForEach(command => command.DeploymentModels)
            .SetValidator(new AgentDeploymentModelRequestValidator());
        RuleFor(command => command.Functions!).Must(AgentFunctionSelection.IsValid)
            .When(command => command.Functions is not null)
            .WithMessage(AgentFunctionSelection.InvalidMessage)
            .WithErrorCode("AGENT_FUNCTIONS_INVALID");
        RuleFor(command => command.SessionSetup).Custom((setup, context) =>
        {
            if (Sessions.AgentSessionSetupRules.Check(setup) is { } error) context.AddFailure("sessionSetup", error);
        });
        RuleForEach(command => command.Ontology!.Packs!)
            .Must(pack => pack?.ActionTypes is null || AgentActionSelection.IsValid(pack.ActionTypes))
            .When(command => command.Ontology?.Packs is not null)
            .WithMessage(AgentActionSelection.InvalidMessage)
            .WithErrorCode("AGENT_ACTIONS_INVALID");
    }
}

public sealed class UpdateAgentCommandValidator : AbstractValidator<UpdateAgentCommand>
{
    public UpdateAgentCommandValidator()
    {
        RuleFor(command => command.Id).NotEmpty();
        RuleFor(command => command.TenantId).NotEmpty();
        RuleFor(command => command.Visibility).IsInEnum().When(command => command.Visibility is not null);
        RuleFor(command => command.Name).NotEmpty().MaximumLength(120);
        RuleFor(command => command.Description).MaximumLength(1000);
        RuleFor(command => command.Instructions).MaximumLength(20000);
        When(command => command.DeploymentModels is not null, () =>
        {
            RuleFor(command => command.DeploymentModels)
                .Cascade(CascadeMode.Stop)
                .NotEmpty()
                .Must(models => models is not null &&
                    models.Select(model => model.AiModelDeploymentId).Distinct().Count() == models.Count)
                .WithMessage("A model deployment can only be selected once.")
            .WithErrorCode("AGENT_MODEL_DUPLICATE");
            RuleFor(command => command.DeploymentModels)
                .Must(models => models is null || models.Count(model => model.IsDefault) == 1)
                .WithMessage("Exactly one selected model deployment must be the default.")
            .WithErrorCode("AGENT_DEFAULT_MODEL_ONE");
            RuleForEach(command => command.DeploymentModels!)
                .SetValidator(new AgentDeploymentModelRequestValidator());
        });
        RuleFor(command => command.Functions!).Must(AgentFunctionSelection.IsValid)
            .When(command => command.Functions is not null)
            .WithMessage(AgentFunctionSelection.InvalidMessage)
            .WithErrorCode("AGENT_FUNCTIONS_INVALID");
        RuleFor(command => command.SessionSetup).Custom((setup, context) =>
        {
            if (Sessions.AgentSessionSetupRules.Check(setup) is { } error) context.AddFailure("sessionSetup", error);
        });
        RuleForEach(command => command.Ontology!.Packs!)
            .Must(pack => pack?.ActionTypes is null || AgentActionSelection.IsValid(pack.ActionTypes))
            .When(command => command.Ontology?.Packs is not null)
            .WithMessage(AgentActionSelection.InvalidMessage)
            .WithErrorCode("AGENT_ACTIONS_INVALID");
    }
}

internal sealed class AgentDeploymentModelRequestValidator
    : AbstractValidator<AgentDeploymentModelRequest>
{
    public AgentDeploymentModelRequestValidator()
    {
        RuleFor(model => model.AiModelDeploymentId).NotEmpty();
        RuleFor(model => model.Temperature)
            .Must(value => value is null or (>= 0 and <= 2))
            .WithMessage("Temperature must be between 0 and 2.")
            .WithErrorCode("AGENT_TEMPERATURE_INVALID");
        RuleFor(model => model.MaxTokens)
            .Must(value => value is null or > 0)
            .WithMessage("MaxTokens must be greater than zero when provided.")
            .WithErrorCode("AGENT_MAX_TOKENS_INVALID");
    }
}

public sealed class ArchiveAgentCommandValidator : AbstractValidator<ArchiveAgentCommand>
{
    public ArchiveAgentCommandValidator()
    {
        RuleFor(command => command.Id).NotEmpty();
        RuleFor(command => command.TenantId).NotEmpty();
    }
}

public sealed class PublishAgentCommandValidator : AbstractValidator<PublishAgentCommand>
{
    public PublishAgentCommandValidator()
    {
        RuleFor(command => command.Id).NotEmpty();
        RuleFor(command => command.TenantId).NotEmpty();
    }
}

public sealed class GetAgentByIdQueryValidator : AbstractValidator<GetAgentByIdQuery>
{
    public GetAgentByIdQueryValidator()
    {
        RuleFor(query => query.Id).NotEmpty();
        RuleFor(query => query.TenantId).NotEmpty();
    }
}

public sealed class GetAgentsQueryValidator : AbstractValidator<GetAgentsQuery>
{
    public GetAgentsQueryValidator()
    {
        RuleFor(query => query.TenantId).NotEmpty();
        RuleFor(query => query.SearchTerm).MaximumLength(120);
    }
}

public sealed class GetAgentsQueryParametersValidator
    : AbstractValidator<GetAgentsQueryParameters>
{
    public GetAgentsQueryParametersValidator()
    {
        RuleFor(query => query.SearchTerm)
            .MaximumLength(120);
    }
}

internal static class AgentJsonValidation
{
    public static bool IsJsonObject(string? value)
    {
        try
        {
            using var document = JsonDocument.Parse(value!);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

internal static class AgentFunctionSelection
{
    public const string InvalidMessage = "Functions must be distinct, known LumoraOntology function names.";

    public static bool IsValid(IReadOnlyList<string> functions) =>
        functions.Count <= OntologyFunctionApiNames.All.Count &&
        functions.All(OntologyFunctionApiNames.IsKnown) &&
        functions.Distinct(StringComparer.Ordinal).Count() == functions.Count;
}

internal static class AgentActionSelection
{
    public const int MaxNameLength = 100;
    public const string InvalidMessage = "Action types must be at most 100 distinct, non-empty action type names.";

    public static bool IsValid(IReadOnlyList<string> names) =>
        names.Count <= Services.AgentOntologyScopeService.MaxActionTypes &&
        names.All(name => !string.IsNullOrWhiteSpace(name) && name.Length <= MaxNameLength) &&
        names.Distinct(StringComparer.Ordinal).Count() == names.Count;
}
