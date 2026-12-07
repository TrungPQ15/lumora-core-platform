using System.Text.Json;
using System.Text.Json.Serialization;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Sessions;

// Phase 16 (P1), after Palantir's Agent Builder: what an agent needs before its first model call.
// - Inputs: values given when a session starts (chat asks for them; evaluation cases and, later, automations pass them).
// - Variables: object sets read from the agent's ontology before the model is called, with the person's permissions;
//   a variable never applies an action (P16-D1).
// - InitialMessage: the task when a session starts without a person typing one.
// - ObjectScope: the object types (and, per type, the properties) the agent may read; null allows the whole pack.
public sealed record AgentSessionSetup(
    IReadOnlyList<AgentInputDefinition>? Inputs = null,
    IReadOnlyList<AgentVariableDefinition>? Variables = null,
    string? InitialMessage = null,
    IReadOnlyList<AgentObjectScopeEntry>? ObjectScope = null,
    // P3: when set, the session ends with this typed output (Agent Builder's "Ends after first valid output") through the
    // session.output function; when null the session stays open as a conversation.
    IReadOnlyList<AgentOutputField>? Output = null,
    // Phase 17 (Chatbot Studio's conversation settings): the message box's placeholder and example prompts an empty
    // chat offers; they start a conversation, they never instruct the model.
    string? InputPlaceholder = null,
    IReadOnlyList<string>? StarterPrompts = null,
    // Phase 17 (AIP skills): instructions the model loads with skills.load only when a skill's description fits the
    // request, so long workflows do not cost tokens on every turn.
    IReadOnlyList<AgentSkillDefinition>? Skills = null,
    // Phase 18 (P18-D1): the workspace's MCP connectors this agent may use, frozen with each published version. Connectors
    // deleted or disabled later are skipped.
    IReadOnlyList<Guid>? Connectors = null,
    // Whether a direct chat also gets the plugins the person added and turned on. Off keeps the agent to its own
    // plugins, for example when it reads data that must not reach other services. Frozen with each published version.
    bool PersonalPlugins = false,
    // Whether the chat screens leave out the function calls under a reply. Display only: they are still recorded and
    // sent. The chat reads this from the agent as it is now. (Reasoning summaries are a model deployment setting.)
    bool HideFunctionCalls = false)
{
    public const int MaxOutputFields = 20;
    public const int MaxInputPlaceholderLength = 120;
    public const int MaxStarterPrompts = 4;
    public const int MaxStarterPromptLength = 200;
    public const int MaxSkills = 10;
    public IReadOnlyList<string> StarterPromptList => StarterPrompts ?? [];
    public IReadOnlyList<AgentSkillDefinition> SkillList => Skills ?? [];
    public IReadOnlyList<Guid> ConnectorList => Connectors ?? [];
    public bool EndsWithOutput => Output is { Count: > 0 };

    // The JSON schema session.output takes, or null for a conversation.
    public string? OutputSchema() => EndsWithOutput
        ? Ontology.Functions.SessionOutputFunction.SchemaFor(Output!.Select(field =>
            (field.Name, field.Type.ToString(), field.Required, field.Description, field.Values)).ToArray())
        : null;

    public const int MaxInputs = 10;
    public const int MaxVariables = 8;
    public const int MaxInitialMessageLength = 4000;
    public const int MaxInputValueLength = 200;

    public IReadOnlyList<AgentInputDefinition> InputList => Inputs ?? [];
    public IReadOnlyList<AgentVariableDefinition> VariableList => Variables ?? [];
    public bool IsEmpty => InputList.Count == 0 && VariableList.Count == 0 && string.IsNullOrWhiteSpace(InitialMessage) &&
        ObjectScope is null && !EndsWithOutput && string.IsNullOrWhiteSpace(InputPlaceholder) && StarterPromptList.Count == 0 &&
        SkillList.Count == 0 && ConnectorList.Count == 0 && !PersonalPlugins && !HideFunctionCalls;
}

// A skill: Name is what skills.load takes (lowercase letters, digits and '-'); Description tells the model when the skill
// applies; Content (Markdown) is what it receives when it loads the skill.
// Phase 21: a skill package (a plugin's skill) may name its licence; at run time PluginId and Files say where its bundled files
// are (skills.read_file). Packages allow longer descriptions and content than skills written on an agent.
public sealed record AgentSkillDefinition(string Name, string Description, string Content, string? License = null,
    Guid? PluginId = null, IReadOnlyList<string>? Files = null)
{
    public const int MaxNameLength = 40;
    public const int MaxDescriptionLength = 300;
    public const int MaxContentLength = 8000;
    public const int MaxPackageDescriptionLength = 1024;
    public const int MaxPackageContentLength = 120_000;
    public const int MaxLicenseLength = 200;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AgentInputType { Text, Number, Date, Boolean, Object }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AgentOutputType { Text, Number, Boolean, Enum }

// One field of a typed session output; Enum fields list their allowed values.
public sealed record AgentOutputField(
    string Name,
    AgentOutputType Type = AgentOutputType.Text,
    bool Required = true,
    string? Description = null,
    IReadOnlyList<string>? Values = null);

// Name is how instructions and filters refer to the input ({{input.name}}, "$input.name"). An Object input holds the
// primary key of an object of ObjectType.
public sealed record AgentInputDefinition(
    string Name,
    string Label,
    AgentInputType Type = AgentInputType.Text,
    bool Required = false,
    string? ObjectType = null,
    string? Description = null);

// A variable is either a query over ObjectType (Filters, OrderBy) or the objects linked through Link from the objects
// of an earlier variable (FromVariable). A filter value "$input.name" takes the input's value. Hidden variables are
// not shown to the model; they only feed later variables or objects.query (fromVariable).
public sealed record AgentVariableDefinition(
    string Name,
    string? Description = null,
    string? ObjectType = null,
    IReadOnlyList<AgentVariableFilter>? Filters = null,
    AgentVariableSort? OrderBy = null,
    string? FromVariable = null,
    string? Link = null,
    IReadOnlyList<string>? Properties = null,
    int? Limit = null,
    bool Hidden = false)
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 50;
    public bool IsLinkStep => FromVariable is not null;
}

public sealed record AgentVariableFilter(
    string Property,
    [property: JsonConverter(typeof(JsonStringEnumConverter))] OntologyFilterOperator Operator,
    JsonElement? Value = null);

public sealed record AgentVariableSort(string Property, bool Descending = false);

// Properties null: every property of the type; the primary key and title are always readable.
public sealed record AgentObjectScopeEntry(string ObjectType, IReadOnlyList<string>? Properties = null);

public static class AgentSessionSetupJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static AgentSessionSetup? Read(JsonDocument? document)
    {
        if (document is null) return null;
        try { return document.RootElement.Deserialize<AgentSessionSetup>(Options); }
        catch (JsonException) { return null; }
    }

    public static JsonDocument? Write(AgentSessionSetup? setup) =>
        setup is null || setup.IsEmpty ? null : JsonSerializer.SerializeToDocument(setup, Options);

    // Input values as stored on a session or evaluation case: name -> JSON value.
    public static IReadOnlyDictionary<string, JsonElement> ReadValues(JsonDocument? document) =>
        document?.RootElement.ValueKind == JsonValueKind.Object
            ? document.RootElement.EnumerateObject().ToDictionary(item => item.Name, item => item.Value.Clone(), StringComparer.Ordinal)
            : new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    public static JsonDocument? WriteValues(IReadOnlyDictionary<string, JsonElement>? values) =>
        values is not { Count: > 0 } ? null : JsonSerializer.SerializeToDocument(values, Options);
}
