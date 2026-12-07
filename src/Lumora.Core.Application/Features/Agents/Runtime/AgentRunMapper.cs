using System.Text.Json;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Runtime;

public static class AgentRunMapper
{
    // Reasoning summaries are shown with restored history; longer ones are cut here and stay complete
    // in the run detail.
    public const int MaxSummaryReasoningLength = 4_000;

    public static AgentChatRunSummaryResponse Summary(AgentRunEntity run) =>
        new(run.Id, run.Status, ThinkingMs(run),
            run.Steps.OrderBy(step => step.Sequence).Select(step => new AgentChatRunStepSummaryResponse(
                step.Id, step.Kind, step.Name, step.InputSummary, step.Status, DurationMs(step), step.ErrorCode,
                step.Kind == AgentRunStepKind.Reasoning ? Bound(step.Output, MaxSummaryReasoningLength) : null))
            .ToArray());

    private static string? Bound(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength - 1), "…");

    public static AgentChatRunResponse Detail(AgentRunEntity run) =>
        new(run.Id, run.Status, run.PolicyVersion, run.ModelCallCount, run.InputTokenCount, run.OutputTokenCount,
            run.ErrorCode, run.StartedAt, run.CompletedAt, ThinkingMs(run),
            run.Steps.OrderBy(step => step.Sequence).Select(step => new AgentChatRunStepResponse(
                step.Id, step.Sequence, step.Kind, step.Name, step.InputSummary, step.Status, step.Input, step.Output,
                step.ErrorCode, step.StartedAt, step.CompletedAt, DurationMs(step))).ToArray(),
            Citations(run.Citations));

    // Until the first text; a reply without model text (the agent's question form, a typed result) thought until it ended.
    public static int? ThinkingMs(AgentRunEntity run) => (run.FirstOutputAt ?? run.CompletedAt) is { } first
        ? (int)Math.Max(0, (first - run.StartedAt).TotalMilliseconds)
        : null;

    public static long? DurationMs(AgentRunStepEntity step) => step.CompletedAt is { } completed
        ? (long)Math.Max(0, (completed - step.StartedAt).TotalMilliseconds)
        : null;

    public static IReadOnlyList<AgentChatCitationResponse> Citations(IReadOnlyList<OntologyCitation> citations) =>
        citations.Select(citation => new AgentChatCitationResponse(
            citation.Marker, citation.KnowledgeFileId, citation.FileName, citation.Quote, citation.Kind,
            citation.ObjectType, citation.ObjectKey, citation.PackId, citation.Url)).ToArray();

    // Stored citations are display data; malformed entries are skipped rather than failing the history page.
    public static IReadOnlyList<AgentChatCitationResponse> Citations(JsonDocument? stored)
    {
        if (stored?.RootElement is not { ValueKind: JsonValueKind.Array } items) return [];
        var citations = new List<AgentChatCitationResponse>();
        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("marker", out var marker) || marker.GetString() is not { } markerText ||
                !item.TryGetProperty("fileName", out var fileName) || fileName.GetString() is not { } fileNameText)
                continue;
            var quote = item.TryGetProperty("quote", out var quoteValue) ? quoteValue.GetString() ?? "" : "";
            var kind = item.TryGetProperty("kind", out var kindValue) && kindValue.GetString() is { } kindText
                ? kindText : OntologyCitationKinds.Knowledge;
            string? Text(string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            Guid? Id(string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
                value.TryGetGuid(out var id) ? id : null;
            if (kind == OntologyCitationKinds.Web)
            {
                if (Text("url") is { } url && Uri.TryCreate(url, UriKind.Absolute, out var page) && page.Scheme is "http" or "https")
                    citations.Add(new(markerText, null, fileNameText, quote, kind, Url: url));
            }
            else if (kind == OntologyCitationKinds.Object)
            {
                if (Text("objectType") is { } objectType && Text("objectKey") is { } objectKey && Id("packId") is { } packId)
                    citations.Add(new(markerText, null, fileNameText, quote, kind, objectType, objectKey, packId));
            }
            else if (Id("knowledgeFileId") is { } knowledgeFileId)
            {
                citations.Add(new(markerText, knowledgeFileId, fileNameText, quote));
            }
        }
        return citations;
    }
}
