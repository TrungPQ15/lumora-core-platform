using System.Text.Json;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Ontology.Functions;

// memory.update (Phase 18, P18-D4): the agent remembers lasting facts about the person (name, role, preferences, goals)
// across their direct chats with it, and forgets them on request. Changes are staged on the request's database context
// and saved with the reply. Only direct chat provides a memory scope, so groups, evaluations and automations never see
// or change a person's memories.
public sealed class MemoryUpdateFunction(IAgentMemoryRepository memories) : IOntologyFunction
{
    public string ApiName => OntologyFunctionApiNames.MemoryUpdate;
    public string DisplayName => "Memory";

    public string Description =>
        "Remember lasting facts about the person for later conversations with you (their name, role, preferences, ongoing " +
        "goals), or forget remembered facts by label (M1, M2, ...). Remember only what the person shares about themselves " +
        "or asks you to remember; never passwords, codes or other secrets. To correct a fact, forget the old one and " +
        "remember the new one in the same call.";

    // Limits as in AgentMemoryLimits (3 per call, 300 characters, 30 per person and agent).
    public string ParameterSchema => """
        {"type":"object","additionalProperties":false,"properties":{
          "remember":{"type":"array","maxItems":3,"items":{"type":"string","minLength":1,"maxLength":300},
            "description":"Short facts to remember, each one self-contained, in the person's language."},
          "forget":{"type":"array","maxItems":30,"items":{"type":"string","pattern":"^M[0-9]{1,3}$"},
            "description":"Labels of remembered facts to forget."}}}
        """;

    public Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken) =>
        Task.FromResult(context.Memory is not null);

    public string SummarizeInput(JsonElement arguments)
    {
        var remember = Strings(arguments, "remember");
        var forget = Strings(arguments, "forget");
        return string.Join(" · ", new[]
        {
            remember.Count > 0 ? "+ " + string.Join("; ", remember) : null,
            forget.Count > 0 ? "− " + string.Join(", ", forget) : null
        }.OfType<string>());
    }

    public async Task<OntologyFunctionResult> ExecuteAsync(
        OntologyFunctionContext context, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (context.Memory is not { } scope)
            return OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.InvalidArguments, "Memory is not available here.");
        var remember = Strings(arguments, "remember").Select(text => text.Trim()).Where(text => text.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var forget = Strings(arguments, "forget").Select(label => label.Trim().ToUpperInvariant()).Distinct().ToArray();
        if (remember.Length == 0 && forget.Length == 0)
            return OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.InvalidArguments, "Give facts to remember or labels to forget.");
        if (remember.Length > AgentMemoryLimits.MaxSavedPerCall || remember.Any(text => text.Length > AgentMemoryLimits.MaxContentLength))
            return OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.InvalidArguments,
                $"Remember at most {AgentMemoryLimits.MaxSavedPerCall} facts per call, each at most {AgentMemoryLimits.MaxContentLength} characters.");
        var unknown = forget.Where(label => scope.Entries.All(entry => entry.Label != label)).ToArray();
        if (unknown.Length > 0)
            return OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.InvalidArguments,
                $"Unknown labels: {string.Join(", ", unknown)}. Remembered: {string.Join(", ", scope.Entries.Select(entry => entry.Label))}.");
        var kept = scope.Entries.Where(entry => !forget.Contains(entry.Label)).ToArray();
        var added = remember.Where(text => kept.All(entry => !string.Equals(entry.Content, text, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (kept.Length + added.Length > AgentMemoryLimits.MaxPerPersonAndAgent)
            return OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.InvalidArguments,
                $"Memory is full ({AgentMemoryLimits.MaxPerPersonAndAgent} facts). Forget outdated facts first, or ask the person which to forget.");

        var forgottenIds = scope.Entries.Where(entry => forget.Contains(entry.Label) && entry.Id is not null)
            .Select(entry => entry.Id!.Value).ToArray();
        if (forgottenIds.Length > 0)
            await memories.DeleteAsync(context.TenantId, context.UserId, context.AgentId, forgottenIds, cancellationToken);
        foreach (var label in forget) scope.Remove(label);
        var labels = new List<string>();
        foreach (var text in added)
        {
            await memories.AddAsync(new AgentMemoryEntity
            {
                TenantId = context.TenantId,
                UserId = context.UserId,
                AgentId = context.AgentId,
                Content = text,
                SessionId = context.SessionId
            }, cancellationToken);
            labels.Add(scope.Add(text));
        }
        var summary = $"Remembered: {(labels.Count == 0 ? "nothing new" : string.Join(", ", labels))}. " +
            $"Forgotten: {(forget.Length == 0 ? "nothing" : string.Join(", ", forget))}. " +
            "Tell the person briefly what you will remember or have forgotten.";
        return OntologyFunctionResult.Success(summary, summary);
    }

    private static IReadOnlyList<string> Strings(JsonElement arguments, string name) =>
        arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToArray()
            : [];
}
