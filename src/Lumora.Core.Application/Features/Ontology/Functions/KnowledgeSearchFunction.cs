using System.Text;
using System.Text.Json;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Application.Features.Ontology.Functions;

// knowledge.search: passages from the calling agent's own knowledge files, labeled with run-wide markers.
public sealed class KnowledgeSearchFunction(
    IAgentProviderBindingRepository bindings,
    IAgentKnowledgeFileRepository knowledgeFiles,
    IKnowledgeSearchService search,
    IOptions<AgentRuntimeOptions> options) : IOntologyFunction
{
    public const string Name = OntologyFunctionApiNames.KnowledgeSearch;
    public const string SearchFailed = "KnowledgeSearchFailed";
    public const string NoKnowledge = "NoKnowledge";
    public const int MaxQueryLength = 500;
    public const int MaxQuoteLength = 300;
    private const int MaxPassageLength = 2_000;

    public string ApiName => Name;
    public string DisplayName => "Knowledge search";

    public string Description =>
        "Search this agent's knowledge files for passages relevant to the user's request. " +
        "Use it before answering questions about the organization's documents, policies, reports or procedures. " +
        "Pass the user's specific terms, names and quoted text in the query. Results are labeled S1, S2, ...; " +
        "cite the passages you use as [S1].";

    public string ParameterSchema =>
        "{\"type\":\"object\",\"properties\":{\"query\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":" +
        MaxQueryLength + ",\"description\":\"What to look for, in the user's own terms.\"}}," +
        "\"required\":[\"query\"],\"additionalProperties\":false}";

    public async Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken) =>
        await GetVectorStoreIdAsync(context, cancellationToken) is not null;

    public string SummarizeInput(JsonElement arguments) => Query(arguments);

    public async Task<OntologyFunctionResult> ExecuteAsync(
        OntologyFunctionContext context, JsonElement arguments, CancellationToken cancellationToken)
    {
        var vectorStoreId = await GetVectorStoreIdAsync(context, cancellationToken);
        if (vectorStoreId is null)
            return OntologyFunctionResult.Failure(NoKnowledge, "This agent has no knowledge files to search.");

        var query = Query(arguments);
        var hits = await search.SearchAsync(vectorStoreId, query, options.Value.KnowledgeSearchMaxResults, cancellationToken);
        if (!hits.IsSuccess)
            return OntologyFunctionResult.Failure(SearchFailed, "Knowledge search is temporarily unavailable.");

        // Only files that belong to this agent resolve; anything else in the store is ignored.
        var providerIds = hits.Value!.Select(hit => hit.ProviderFileId).Distinct(StringComparer.Ordinal).ToArray();
        var files = (await knowledgeFiles.ListByProviderFileIdsAsync(context.TenantId, context.AgentId, providerIds, cancellationToken))
            .GroupBy(file => file.ProviderFileId!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(file => file.UploadedAt).First(),
                StringComparer.Ordinal);
        var passages = hits.Value!
            .Where(hit => files.ContainsKey(hit.ProviderFileId) && !string.IsNullOrWhiteSpace(hit.Text))
            .Select(hit => (File: files[hit.ProviderFileId], hit.Text, hit.Score))
            .ToArray();

        if (passages.Length == 0)
            return OntologyFunctionResult.Success(
                "No matching passages were found in this agent's knowledge files.",
                JsonSerializer.Serialize(Array.Empty<object>()));

        var budget = Math.Max(200, options.Value.MaxFunctionOutputChars / passages.Length - 120);
        var content = new StringBuilder();
        var stored = new List<object>();
        foreach (var passage in passages)
        {
            var quote = Truncate(passage.Text.Trim(), MaxQuoteLength);
            var marker = context.Citations.MarkerFor(passage.File.Id, passage.File.FileName, quote);
            content.Append('[').Append(marker).Append("] ").AppendLine(passage.File.FileName)
                .AppendLine(Truncate(passage.Text.Trim(), Math.Min(MaxPassageLength, budget)))
                .AppendLine();
            stored.Add(new { marker, knowledgeFileId = passage.File.Id, fileName = passage.File.FileName, score = passage.Score, quote });
        }
        content.Append("Cite the passages you use as [S1], [S2], ... using the labels above.");
        return OntologyFunctionResult.Success(content.ToString(), JsonSerializer.Serialize(stored));
    }

    private async Task<string?> GetVectorStoreIdAsync(OntologyFunctionContext context, CancellationToken cancellationToken)
    {
        var binding = await bindings.GetActiveByAgentForTenantAsync(
            context.AgentId, context.TenantId, AgentProviderNames.MicrosoftFoundry, cancellationToken);
        return string.IsNullOrWhiteSpace(binding?.ProviderVectorStoreId) ? null : binding.ProviderVectorStoreId;
    }

    private static string Query(JsonElement arguments) =>
        arguments.TryGetProperty("query", out var query) ? query.GetString()?.Trim() ?? "" : "";

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength - 1), "…");
}
