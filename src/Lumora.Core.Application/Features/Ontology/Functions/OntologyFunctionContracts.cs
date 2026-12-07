using System.Text.Json;
using System.Text.RegularExpressions;

namespace Lumora.Core.Application.Features.Ontology.Functions;

// Who is calling and on whose behalf. Functions must scope every read to this tenant, agent and user.
public sealed record OntologyFunctionContext(
    Guid TenantId,
    Guid UserId,
    Guid AgentId,
    Guid SessionId,
    Guid RunId,
    OntologyCitationScope Citations,
    IReadOnlyList<OntologyStagedFile>? StagedFiles = null,
    // The agent's ontology pack version, for functions that read its objects (Phase 4).
    Lumora.Core.Application.Features.Ontology.Engine.OntologyObjectScope? ObjectScope = null,
    // Action proposals made in this run; the chat streams each one as it is made (Phase 5).
    OntologyActionProposals? Proposals = null,
    // The reply can deliver files the code interpreter writes (direct chat), so files.analyze is offered even when
    // nothing is attached, to create files such as a PDF handout.
    bool CanCreateFiles = false,
    // Object sets prepared before the reply (the agent's variables, Phase 16); objects.query may start from one.
    IReadOnlyList<OntologyObjectSet>? ObjectSets = null,
    // Pauses and outputs of a session run (Phase 16); null where a run cannot pause (groups, evaluations).
    OntologySessionSignals? Signals = null,
    // The agent's skills (Phase 17); skills.load is offered when there is at least one.
    IReadOnlyList<Lumora.Core.Application.Features.Agents.Sessions.AgentSkillDefinition>? Skills = null,
    // The MCP connectors chosen in the agent's session setup, resolved with their tokens (Phase 18); connectors.call is
    // offered when there is at least one.
    IReadOnlyList<Lumora.Core.Application.Features.Agents.Contracts.AgentChatMcpServer>? Connectors = null,
    // What the agent remembers about this person (Phase 18); only direct chat sets it, so memory.update is offered only there.
    AgentMemoryScope? Memory = null);

// The person's memories of the agent during one run, labelled M1, M2, ... in the order the instructions list them.
// memory.update changes the list and stages the database changes, which are saved with the reply.
public sealed class AgentMemoryScope(IReadOnlyList<Lumora.Core.Domain.Entities.AgentMemoryEntity> memories)
{
    private readonly List<(string Label, Guid? Id, string Content)> _entries =
        memories.Select((memory, index) => ($"M{index + 1}", (Guid?)memory.Id, memory.Content)).ToList();
    private int _next = memories.Count;

    public IReadOnlyList<(string Label, Guid? Id, string Content)> Entries => _entries;

    public string Add(string content)
    {
        var label = $"M{++_next}";
        _entries.Add((label, null, content));
        return label;
    }

    public bool Remove(string label) => _entries.RemoveAll(entry => entry.Label == label) > 0;
}

// What session functions ask the run loop to do after the current tool calls (Phase 16): pause for the person's answer
// (clarification.request) or end with the typed output (session.output). OutputSchema is the agent's output, if any.
public sealed class OntologySessionSignals(string? outputSchema = null)
{
    public string? OutputSchema { get; } = outputSchema;
    // The form the agent asks the person to fill (clarification.request): an optional intro and one or more questions.
    public string? Question { get; private set; }
    public IReadOnlyList<ClarificationQuestion>? Questions { get; private set; }
    public JsonElement? Output { get; private set; }
    public bool IsPaused => Questions is not null;

    public void Ask(string? intro, IReadOnlyList<ClarificationQuestion> questions)
    {
        Questions = questions;
        Question = !string.IsNullOrWhiteSpace(intro) ? intro.Trim()
            : questions.Count == 1 ? questions[0].Question : "A few details are needed.";
    }

    public void Return(JsonElement output) => Output = output.Clone();
}

// One field of the agent's form. Type decides the input: text, longText, number, date, time, dateTime, yesNo, choice (one of
// Options) or multiChoice (several). AllowOther adds "Other" with a text box to choice fields.
public sealed record ClarificationQuestion(
    string Id,
    string Question,
    string Type = ClarificationQuestionTypes.Text,
    IReadOnlyList<string>? Options = null,
    bool AllowOther = false,
    bool Required = true,
    string? Placeholder = null);

public static class ClarificationQuestionTypes
{
    // The most fields one form may ask (the function's schema and the answers a send may carry).
    public const int MaxFields = 8;
    public const int MaxAnswerLength = 1000;
    public const string Text = "text";
    public const string LongText = "longText";
    public const string Number = "number";
    public const string Date = "date";
    public const string Time = "time";
    public const string DateTime = "dateTime";
    public const string YesNo = "yesNo";
    public const string Choice = "choice";
    public const string MultiChoice = "multiChoice";
    public static readonly IReadOnlyList<string> All = [Text, LongText, Number, Date, Time, DateTime, YesNo, Choice, MultiChoice];
    public static bool HasOptions(string type) => type is Choice or MultiChoice;
}

// A named set of objects of one type, read before the reply (an agent variable), by primary key.
public sealed record OntologyObjectSet(string Name, string ObjectType, IReadOnlyList<string> PrimaryKeys);

/// <summary>Collects the action proposals a run makes so the chat can show a confirmation card for each.</summary>
public sealed class OntologyActionProposals
{
    private readonly List<Actions.ActionProposalResponse> _items = [];
    private int _drained;

    public IReadOnlyList<Actions.ActionProposalResponse> Items => _items;

    public void Add(Actions.ActionProposalResponse proposal) => _items.Add(proposal);

    // Proposals added since the last call.
    public IReadOnlyList<Actions.ActionProposalResponse> TakeNew()
    {
        var fresh = _items.Skip(_drained).ToList();
        _drained = _items.Count;
        return fresh;
    }
}

// A thread attachment staged with the provider so provider-hosted functions (file analysis) can read it.
public sealed record OntologyStagedFile(Guid AttachmentId, string FileName, string ContentType, string ProviderFileId);

// AppExecuted functions run in Lumora through the registry; ProviderHosted functions are executed by the model
// provider (for example its code interpreter) and only described and traced by Lumora.
public enum OntologyFunctionKind { AppExecuted, ProviderHosted }

public sealed record OntologyFunctionDescriptor(string ApiName, string DisplayName, string Description, OntologyFunctionKind Kind);

public static class OntologyCitationKinds
{
    public const string Knowledge = "Knowledge";
    public const string Object = "Object";
    public const string Web = "Web";
}

// A run-wide source. Knowledge citations point at a file passage; object citations (Phase 4) at one ontology
// object, with FileName holding its display label ("Office TK1 · Tokyo 1 office"); web citations at a page (Url), with
// FileName holding its title or host.
public sealed record OntologyCitation(
    string Marker,
    Guid? KnowledgeFileId,
    string FileName,
    string Quote,
    string Kind = OntologyCitationKinds.Knowledge,
    string? ObjectType = null,
    string? ObjectKey = null,
    Guid? PackId = null,
    string? Url = null);

// ModelContent goes back to the model; Output is the bounded record stored in the run trace.
public sealed record OntologyFunctionResult(
    bool Succeeded,
    string ModelContent,
    string? Output,
    string? ErrorCode)
{
    public static OntologyFunctionResult Success(string modelContent, string? output = null) =>
        new(true, modelContent, output, null);

    // The message is shown to the model so it can correct its call or explain the failure.
    public static OntologyFunctionResult Failure(string errorCode, string modelMessage) =>
        new(false, modelMessage, null, errorCode);
}

// A function offered to the model. ToolName is the provider-safe form of ApiName.
public sealed record OntologyFunctionTool(
    string ToolName,
    string ApiName,
    string DisplayName,
    string Description,
    string ParameterSchema,
    OntologyFunctionKind Kind = OntologyFunctionKind.AppExecuted);

// How a call is shown before it runs. InputSummary is empty when the arguments are invalid.
public sealed record OntologyFunctionCallDescription(string ApiName, string DisplayName, string InputSummary);

// Input, when set, replaces the stored step input (provider-hosted calls only know their code at the end).
public sealed record OntologyFunctionInvocation(
    string ApiName,
    string InputSummary,
    OntologyFunctionResult Result,
    string? Input = null);

// Assigns run-wide source markers (S1, S2, ...). The same passage of the same file keeps its marker
// across several searches in one run, so answers never cite two different sources as [S1].
public sealed class OntologyCitationScope
{
    private readonly List<OntologyCitation> _citations = [];

    public IReadOnlyList<OntologyCitation> Citations => _citations;

    public string MarkerFor(Guid knowledgeFileId, string fileName, string quote)
    {
        var existing = _citations.FirstOrDefault(citation =>
            citation.KnowledgeFileId == knowledgeFileId && citation.Quote == quote);
        if (existing is not null) return existing.Marker;
        var marker = $"S{_citations.Count + 1}";
        _citations.Add(new(marker, knowledgeFileId, fileName, quote));
        return marker;
    }

    // The same object keeps one marker across several queries in a run.
    public string MarkerForObject(Guid packId, string objectType, string objectKey, string label, string quote)
    {
        var existing = _citations.FirstOrDefault(citation => citation.Kind == OntologyCitationKinds.Object &&
            citation.PackId == packId && citation.ObjectType == objectType && citation.ObjectKey == objectKey);
        if (existing is not null) return existing.Marker;
        var marker = $"S{_citations.Count + 1}";
        _citations.Add(new(marker, null, label, quote, OntologyCitationKinds.Object, objectType, objectKey, packId));
        return marker;
    }

    // A page the answer cites (web search). The model links pages itself, so the marker only orders the sources.
    public string MarkerForWeb(string url, string? title)
    {
        var existing = _citations.FirstOrDefault(citation => citation.Kind == OntologyCitationKinds.Web && citation.Url == url);
        if (existing is not null) return existing.Marker;
        var marker = $"S{_citations.Count + 1}";
        var label = string.IsNullOrWhiteSpace(title)
            ? Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url
            : title.Trim();
        _citations.Add(new(marker, null, label.Length > 200 ? label[..200] : label, "", OntologyCitationKinds.Web, Url: url));
        return marker;
    }
}

public static partial class OntologyFunctionNames
{
    // Provider tool names allow letters, digits, underscores and hyphens only; ontology API names use dots.
    public static string ToToolName(string apiName) => apiName.Replace('.', '_');

    public static bool IsValidToolName(string name) => ToolName().IsMatch(name);

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex ToolName();
}

public interface IOntologyFunction
{
    // Stable ontology name, for example "knowledge.search".
    string ApiName { get; }
    string DisplayName { get; }

    // Given to the model as the tool description.
    string Description { get; }

    // JSON Schema subset understood by OntologyArgumentValidator.
    string ParameterSchema { get; }

    OntologyFunctionKind Kind => OntologyFunctionKind.AppExecuted;

    // System functions (Phase 16, session.output) are offered by the runtime, never chosen in the catalog or limited by a
    // tenant's allowed list.
    bool IsSystem => false;

    // The schema offered in this context; session.output builds it from the agent's output fields.
    string ParameterSchemaFor(OntologyFunctionContext context) => ParameterSchema;

    Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken);

    // Short, user-facing description of the call, for example the search query.
    string SummarizeInput(JsonElement arguments);

    Task<OntologyFunctionResult> ExecuteAsync(
        OntologyFunctionContext context, JsonElement arguments, CancellationToken cancellationToken);
}

public interface IOntologyFunctionRegistry
{
    IReadOnlyList<OntologyFunctionDescriptor> Catalog { get; }

    // Only functions the agent selected and that are usable in this context (for example knowledge exists).
    Task<IReadOnlyList<OntologyFunctionDescriptor>> CatalogForTenantAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<IReadOnlyList<OntologyFunctionTool>> GetAvailableToolsAsync(
        OntologyFunctionContext context, IReadOnlyCollection<string> selectedApiNames, CancellationToken cancellationToken);

    OntologyFunctionCallDescription Describe(string toolName, string argumentsJson);

    // Never throws for invalid input or function failures; only caller cancellation propagates.
    Task<OntologyFunctionInvocation> InvokeAsync(
        OntologyFunctionContext context, string toolName, string argumentsJson, CancellationToken cancellationToken);
}
