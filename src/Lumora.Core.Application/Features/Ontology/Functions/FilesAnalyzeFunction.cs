using System.Text.Json;
using Lumora.Core.Domain.Constants;

namespace Lumora.Core.Application.Features.Ontology.Functions;

// files.analyze: the provider's code interpreter reads the thread's attached files in an isolated container and,
// where the reply can deliver files, creates files (PDF, Word, Excel, ...) for the person to download. Lumora stages
// the files, enables the tool, traces each code run and delivers cited outputs; it never runs code.
public sealed class FilesAnalyzeFunction : IOntologyFunction
{
    public string ApiName => OntologyFunctionApiNames.FilesAnalyze;
    public string DisplayName => "Code interpreter";

    public string Description =>
        "Run Python in a sandbox: read the files attached to this conversation (sheets, tables, documents) and " +
        "calculate exact figures, or create files such as PDF, Word, Excel or CSV for the person to download.";

    public string ParameterSchema => """{"type":"object","properties":{}}""";

    public OntologyFunctionKind Kind => OntologyFunctionKind.ProviderHosted;

    public Task<bool> IsAvailableAsync(OntologyFunctionContext context, CancellationToken cancellationToken) =>
        Task.FromResult(context.StagedFiles is { Count: > 0 } || context.CanCreateFiles);

    // The summary of a code run is its first meaningful line, usually a comment describing the step.
    public string SummarizeInput(JsonElement arguments) => "";

    public Task<OntologyFunctionResult> ExecuteAsync(
        OntologyFunctionContext context, JsonElement arguments, CancellationToken cancellationToken) =>
        throw new NotSupportedException("files.analyze is executed by the model provider.");
}
