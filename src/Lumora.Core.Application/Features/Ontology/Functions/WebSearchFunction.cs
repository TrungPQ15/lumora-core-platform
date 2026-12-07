using System.Text.Json;
using Lumora.Core.Domain.Constants;

namespace Lumora.Core.Application.Features.Ontology.Functions;

// web.search: the provider's hosted web search (Azure Web IQ). The model decides when to search; Lumora enables the tool,
// traces each search (its query and the pages found) and keeps the pages the answer cites as Web citations. It reads no
// organization data, and each search is billed by the provider on top of the tokens.
public sealed class WebSearchFunction : IOntologyFunction
{
    public string ApiName => OntologyFunctionApiNames.WebSearch;
    public string DisplayName => "Web search";

    public string Description =>
        "Search the public web for current or general information (news, prices, product documentation, public facts) " +
        "and cite the pages used. Queries leave the organization.";

    public string ParameterSchema => """{"type":"object","properties":{}}""";

    public OntologyFunctionKind Kind => OntologyFunctionKind.ProviderHosted;

    public Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken) =>
        Task.FromResult(true);

    public string SummarizeInput(JsonElement arguments) => "";

    public Task<OntologyFunctionResult> ExecuteAsync(
        OntologyFunctionContext context, JsonElement arguments, CancellationToken cancellationToken) =>
        throw new NotSupportedException("web.search is executed by the model provider.");
}
