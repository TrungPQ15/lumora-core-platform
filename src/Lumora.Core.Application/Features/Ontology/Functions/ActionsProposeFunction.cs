using System.Text;
using System.Text.Json;
using Lumora.Core.Application.Features.Ontology.Actions;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Constants;

namespace Lumora.Core.Application.Features.Ontology.Functions;

/// <summary>
/// actions.propose: proposes an action type of the agent's pack on behalf of the invoking user. Nothing changes until
/// a person confirms the proposal in chat (or a workspace owner approves it), so the model must never report it as done.
/// </summary>
public sealed class ActionsProposeFunction(IOntologyActionService actions) : IOntologyFunction
{
    public string ApiName => OntologyFunctionApiNames.ActionsPropose;
    public string DisplayName => "Propose action";
    public string Description =>
        "Proposes one of this agent's LumoraOntology action types (listed under Action types in the pack summary) with its " +
        "parameters; an object parameter takes the object's primary key. Nothing changes until the user confirms the proposal " +
        "card in the chat (a workspace owner approves actions marked so). Read the objects with objects.query first when you need " +
        "their keys or current values. After proposing, tell the user what you proposed and that it waits for confirmation; never " +
        "say the change is done.";

    public string ParameterSchema => """
        {"type":"object","additionalProperties":false,"required":["actionType","parameters"],"properties":{
          "actionType":{"type":"string","minLength":1,"maxLength":100},
          "parameters":{"type":"object"}
        }}
        """;

    public Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken) =>
        Task.FromResult(context.ObjectScope is { } scope && scope.Model.ActionTypes.Count > 0 && context.Proposals is not null);

    public string SummarizeInput(JsonElement arguments)
    {
        var summary = new StringBuilder(arguments.GetProperty("actionType").GetString());
        if (arguments.TryGetProperty("parameters", out var parameters) && parameters.ValueKind == JsonValueKind.Object)
            foreach (var parameter in parameters.EnumerateObject().Take(6))
                summary.Append(' ').Append(parameter.Name).Append('=')
                    .Append(parameter.Value.ValueKind == JsonValueKind.String ? parameter.Value.GetString() : parameter.Value.GetRawText());
        return summary.ToString();
    }

    public async Task<OntologyFunctionResult> ExecuteAsync(OntologyFunctionContext context, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (context.ObjectScope is not { } scope || context.Proposals is not { } proposals)
            return OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.FunctionFailed, "This agent has no ontology pack.");
        var parameters = arguments.TryGetProperty("parameters", out var value) ? value.Clone() : default;
        var result = await actions.ProposeAsync(scope, context.UserId, new ActionProposalOrigin(context.AgentId, context.RunId, context.SessionId),
            arguments.GetProperty("actionType").GetString()!, parameters, cancellationToken);
        if (!result.IsSuccess)
        {
            var code = result.Error!.Type == Errors.ErrorType.NotFound || result.Error.Type == Errors.ErrorType.Forbidden
                ? OntologyFunctionErrorCodes.AccessDenied
                : OntologyFunctionErrorCodes.InvalidArguments;
            return OntologyFunctionResult.Failure(code, result.Error.Message);
        }
        var proposal = result.Value!;
        proposals.Add(proposal);
        var waitsFor = proposal.Confirmation == Domain.Enums.OntologyActionConfirmation.ApproverConfirms
            ? "a workspace owner's approval"
            : "the user's confirmation in this chat";
        return OntologyFunctionResult.Success(
            $"Proposal created: {proposal.Summary}. Nothing has changed yet; it waits for {waitsFor}. Tell the user what you proposed " +
            "and that it is waiting; do not say it is done.",
            $"{proposal.Summary} (pending)");
    }
}
