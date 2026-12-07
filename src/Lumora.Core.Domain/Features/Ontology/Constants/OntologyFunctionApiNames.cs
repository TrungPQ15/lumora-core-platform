namespace Lumora.Core.Domain.Constants;

// Stable API names of the registered LumoraOntology functions.
public static class OntologyFunctionApiNames
{
    public const string KnowledgeSearch = "knowledge.search";
    public const string FilesAnalyze = "files.analyze";
    // Reads objects of the agent's ontology pack (Phase 4).
    public const string ObjectsQuery = "objects.query";

    // Proposes an action type of the agent's pack; a person confirms it before anything changes (Phase 5).
    public const string ActionsPropose = "actions.propose";

    // Pauses the run to ask the person a question; their next message answers it (Phase 16, Palantir's Request clarification).
    public const string ClarificationRequest = "clarification.request";

    // Searches the public web through the model provider (Azure Web IQ) and cites the pages it used. Opt-in: each search
    // costs extra and the query leaves the organization (Phase 17 follow-up, user 2026-11-22).
    public const string WebSearch = "web.search";

    // Saves and forgets what the agent remembers about the person across conversations (Phase 18, P18-D4). Opt-in: the
    // person's details are kept beyond one conversation.
    public const string MemoryUpdate = "memory.update";

    // System function, never selected: traces calls to the MCP connectors chosen in the agent's session setup (Phase 18).
    public const string ConnectorsCall = "connectors.call";

    // System function, never selected: offered only to agents whose session ends with a typed output (Phase 16).
    public const string SessionOutput = "session.output";

    // System function, never selected: offered to agents that have skills; returns one skill's instructions (Phase 17).
    public const string SkillsLoad = "skills.load";

    // System function, never selected: reads a file bundled with a skill package (Phase 21).
    public const string SkillsReadFile = "skills.read_file";

    public static readonly IReadOnlyList<string> All = [KnowledgeSearch, FilesAnalyze, ObjectsQuery, ActionsPropose, ClarificationRequest, WebSearch, MemoryUpdate];

    // New agents may use every function unless the author removes some.
    // Proposing changes and pausing to ask the person change how the agent behaves, so both are opt-in; web search costs
    // extra and sends queries outside the organization, and memory keeps personal details, so both are opt-in too.
    public static readonly IReadOnlyList<string> Defaults = [KnowledgeSearch, FilesAnalyze, ObjectsQuery];

    public static bool IsKnown(string? name) => name is not null && All.Contains(name, StringComparer.Ordinal);
}
