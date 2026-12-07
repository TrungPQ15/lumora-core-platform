using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Domain.Constants;

namespace Lumora.Core.Application.Features.Ontology.Functions;

// clarification.request (Phase 16, Palantir's Request clarification): the model asks the person a question and the run
// pauses after this turn. The person's next message is returned as this call's result, so the model continues where it
// stopped. Offered only where a run can wait for the person (direct chat).
public sealed class ClarificationRequestFunction : IOntologyFunction
{
    public string ApiName => OntologyFunctionApiNames.ClarificationRequest;
    public string DisplayName => "Request clarification";

    public string Description =>
        "Ask the person for the details you cannot continue without, as one form. Put every missing detail in it at " +
        "once (up to 8 fields): never ask one question, wait, then ask the next. Pick each field's type from what it asks: " +
        "text (names, addresses), longText (descriptions), number (amounts, durations), date, time, dateTime, yesNo, " +
        "choice (one of a few known options) or multiChoice (several). Give options only for choice and multiChoice, and " +
        "set allowOther when the list may not cover every answer. Mark optional fields required: false. The conversation " +
        "pauses until the person submits; their answers come back as this call's result, keyed by field id. Do not ask " +
        "what you can find with other functions.";

    public string ParameterSchema => """
        {"type":"object","additionalProperties":false,"required":["questions"],"properties":{
          "intro":{"type":"string","maxLength":300},
          "questions":{"type":"array","minItems":1,"maxItems":8,"items":{"type":"object","additionalProperties":false,
            "required":["id","question","type"],"properties":{
              "id":{"type":"string","pattern":"^[A-Za-z][A-Za-z0-9_]{0,39}$"},
              "question":{"type":"string","minLength":1,"maxLength":300},
              "type":{"type":"string","enum":["text","longText","number","date","time","dateTime","yesNo","choice","multiChoice"]},
              "options":{"type":"array","maxItems":10,"items":{"type":"string","minLength":1,"maxLength":100}},
              "allowOther":{"type":"boolean"},
              "required":{"type":"boolean"},
              "placeholder":{"type":"string","maxLength":100}
            }}}
        }}
        """;

    public Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken) =>
        Task.FromResult(context.Signals is not null);

    public string SummarizeInput(JsonElement arguments) =>
        string.Join(" · ", Questions(arguments).Select(question => question.Question));

    public Task<OntologyFunctionResult> ExecuteAsync(
        OntologyFunctionContext context, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (context.Signals is not { } signals)
            return Task.FromResult(OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.FunctionFailed, "This conversation cannot pause."));
        var questions = Questions(arguments);
        if (questions.Count == 0 || questions.Select(question => question.Id).Distinct(StringComparer.Ordinal).Count() != questions.Count)
            return Task.FromResult(OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.InvalidArguments,
                "Give each field a different id."));
        if (questions.FirstOrDefault(question => ClarificationQuestionTypes.HasOptions(question.Type) && question.Options is not { Count: >= 2 }) is { } bare)
            return Task.FromResult(OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.InvalidArguments,
                $"Field '{bare.Id}' is a {bare.Type} field, so give it at least two options (or make it a text field)."));
        var intro = arguments.TryGetProperty("intro", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
        signals.Ask(intro, questions);
        // The model never sees this text: the run pauses and the person's answers become the result.
        return Task.FromResult(OntologyFunctionResult.Success("Waiting for the person's answers.", signals.Question));
    }

    private static List<ClarificationQuestion> Questions(JsonElement arguments) =>
        arguments.TryGetProperty("questions", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).Select(Field)
                .Where(item => item.Id.Length > 0 && item.Question.Length > 0).ToList()
            : [];

    private static ClarificationQuestion Field(JsonElement item)
    {
        string Text(string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
        bool? Flag(string name) => item.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
        var type = ClarificationQuestionTypes.All.FirstOrDefault(known => known == Text("type")) ?? ClarificationQuestionTypes.Text;
        var hasOptions = ClarificationQuestionTypes.HasOptions(type);
        var options = hasOptions && item.TryGetProperty("options", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(option => option.ValueKind == JsonValueKind.String).Select(option => option.GetString()!.Trim())
                .Where(option => option.Length > 0).Distinct(StringComparer.Ordinal).ToArray()
            : null;
        return new ClarificationQuestion(Text("id"), Text("question"), type, options, hasOptions && Flag("allowOther") == true,
            Flag("required") ?? true, Text("placeholder") is { Length: > 0 } placeholder ? placeholder : null);
    }
}

// session.output (Phase 16, Agent Builder's "Ends after first valid output"): a system function offered to agents whose
// session ends with a typed output. Its parameters are the agent's output fields; a valid call ends the session.
public sealed class SessionOutputFunction : IOntologyFunction
{
    public string ApiName => OntologyFunctionApiNames.SessionOutput;
    public string DisplayName => "Return output";
    public bool IsSystem => true;

    public string Description =>
        "Return the task's result when it is complete. Fill every field from what you found in this conversation; this " +
        "ends the session, so call it once, at the end.";

    // Without an agent's output fields; the real schema comes from ParameterSchemaFor.
    public string ParameterSchema => """{"type":"object","properties":{}}""";

    public string ParameterSchemaFor(OntologyFunctionContext context) => context.Signals?.OutputSchema ?? ParameterSchema;

    public Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken) =>
        Task.FromResult(context.Signals?.OutputSchema is not null);

    public string SummarizeInput(JsonElement arguments) =>
        string.Join(", ", arguments.EnumerateObject().Take(3).Select(property => property.Name));

    public Task<OntologyFunctionResult> ExecuteAsync(
        OntologyFunctionContext context, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (context.Signals is not { OutputSchema: not null } signals)
            return Task.FromResult(OntologyFunctionResult.Failure(OntologyFunctionErrorCodes.FunctionFailed, "This agent returns no output."));
        signals.Return(arguments);
        return Task.FromResult(OntologyFunctionResult.Success("Output recorded.", arguments.GetRawText()));
    }

    // The JSON schema of an agent's output fields; every required field must be present and nothing else is allowed.
    public static string SchemaFor(IReadOnlyList<(string Name, string Type, bool Required, string? Description, IReadOnlyList<string>? Values)> fields)
    {
        var properties = new JsonObject();
        foreach (var field in fields)
        {
            var property = new JsonObject
            {
                ["type"] = field.Type switch { "Number" => "number", "Boolean" => "boolean", _ => "string" }
            };
            if (field.Type == "Text") property["maxLength"] = 4000;
            if (field.Type == "Enum" && field.Values is { Count: > 0 } values) property["enum"] = new JsonArray(values.Select(value => (JsonNode)value!).ToArray());
            properties[field.Name] = property;
        }
        return new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray(fields.Where(field => field.Required).Select(field => (JsonNode)field.Name!).ToArray()),
            ["properties"] = properties
        }.ToJsonString();
    }
}
