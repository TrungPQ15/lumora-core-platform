namespace Lumora.Core.Api.Features.Agents.Constants;

// Server-sent event names of the chat stream. Clients must ignore names they do not know.
public static class AgentChatStreamEventNames
{
    public const string Start = "start";
    public const string Delta = "delta";
    public const string Complete = "complete";
    public const string Error = "error";
    public const string Reasoning = "reasoning";
    public const string ToolCallStarted = "tool_call.started";
    public const string ToolCallCompleted = "tool_call.completed";
    public const string ActionProposed = "action.proposed";

    // Shown in the activity panel above every ontology function or action call.
    public const string OntologyLabel = "LumoraOntology";
}
