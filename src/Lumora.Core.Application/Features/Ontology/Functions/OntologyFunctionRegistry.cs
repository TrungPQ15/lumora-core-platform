using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Application.Features.Agents.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Application.Features.Ontology.Functions;

public static class OntologyFunctionErrorCodes
{
    public const string UnknownFunction = "UnknownFunction";
    public const string InvalidArguments = "InvalidArguments";
    public const string FunctionTimeout = "FunctionTimeout";
    public const string FunctionFailed = "FunctionFailed";
    // The invoking user may not read the data the function needs; never an empty success.
    public const string AccessDenied = "AccessDenied";
}

public sealed class OntologyFunctionRegistry : IOntologyFunctionRegistry
{
    private const int MaxInputSummaryLength = 200;

    private readonly Dictionary<string, IOntologyFunction> _byToolName = new(StringComparer.Ordinal);
    private readonly TimeSpan _timeout;
    private readonly ILogger<OntologyFunctionRegistry> _logger;
    private readonly ITenantAgentSettingsRepository? _tenantSettings;

    public OntologyFunctionRegistry(
        IEnumerable<IOntologyFunction> functions,
        IOptions<AgentRuntimeOptions> options,
        ILogger<OntologyFunctionRegistry> logger,
        ITenantAgentSettingsRepository? tenantSettings = null)
    {
        _tenantSettings = tenantSettings;
        foreach (var function in functions)
        {
            var toolName = OntologyFunctionNames.ToToolName(function.ApiName);
            if (!OntologyFunctionNames.IsValidToolName(toolName))
                throw new InvalidOperationException($"Function '{function.ApiName}' has no valid tool name.");
            if (!_byToolName.TryAdd(toolName, function))
                throw new InvalidOperationException($"Function tool name '{toolName}' is registered twice.");
        }
        _timeout = options.Value.FunctionTimeout;
        _logger = logger;
    }

    public IReadOnlyList<OntologyFunctionDescriptor> Catalog => _byToolName.Values
        .Where(function => !function.IsSystem)
        .OrderBy(function => function.ApiName, StringComparer.Ordinal)
        .Select(function => new OntologyFunctionDescriptor(function.ApiName, function.DisplayName, function.Description, function.Kind))
        .ToArray();

    public async Task<IReadOnlyList<OntologyFunctionTool>> GetAvailableToolsAsync(
        OntologyFunctionContext context, IReadOnlyCollection<string> selectedApiNames, CancellationToken cancellationToken)
    {
        var tools = new List<OntologyFunctionTool>();
        // Tools the tenant no longer offers stay on the agent but are left out of its runs.
        var allowed = await AllowedForTenantAsync(context.TenantId, cancellationToken);
        foreach (var (toolName, function) in _byToolName.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if ((function.IsSystem || (selectedApiNames.Contains(function.ApiName) && allowed?.Contains(function.ApiName) != false)) &&
                await function.IsAvailableAsync(context, cancellationToken))
                tools.Add(new(toolName, function.ApiName, function.DisplayName, function.Description,
                    function.ParameterSchemaFor(context), function.Kind));
        }
        return tools;
    }

    /// <summary>The catalog narrowed to the function tools the tenant's agents may be given.</summary>
    public async Task<IReadOnlyList<OntologyFunctionDescriptor>> CatalogForTenantAsync(Guid tenantId,
        CancellationToken cancellationToken)
    {
        var allowed = await AllowedForTenantAsync(tenantId, cancellationToken);
        return Catalog.Where(function => allowed?.Contains(function.ApiName) != false).ToArray();
    }

    private async Task<IReadOnlyList<string>?> AllowedForTenantAsync(Guid tenantId, CancellationToken cancellationToken) =>
        _tenantSettings is null ? null : await _tenantSettings.GetAllowedFunctionsAsync(tenantId, cancellationToken);

    public OntologyFunctionCallDescription Describe(string toolName, string argumentsJson)
    {
        if (!_byToolName.TryGetValue(toolName, out var function))
            return new(toolName, toolName, "");
        var summary = OntologyArgumentValidator.TryValidate(function.ParameterSchema, argumentsJson, out var arguments, out _)
            ? Truncate(function.SummarizeInput(arguments), MaxInputSummaryLength)
            : "";
        return new(function.ApiName, function.DisplayName, summary);
    }

    public async Task<OntologyFunctionInvocation> InvokeAsync(
        OntologyFunctionContext context, string toolName, string argumentsJson, CancellationToken cancellationToken)
    {
        if (!_byToolName.TryGetValue(toolName, out var function) || function.Kind != OntologyFunctionKind.AppExecuted)
            return new(toolName, "", OntologyFunctionResult.Failure(
                OntologyFunctionErrorCodes.UnknownFunction, $"The function '{toolName}' is not available."));

        if (!OntologyArgumentValidator.TryValidate(function.ParameterSchemaFor(context), argumentsJson, out var arguments, out var error))
            return new(function.ApiName, "", OntologyFunctionResult.Failure(
                OntologyFunctionErrorCodes.InvalidArguments, $"Invalid arguments: {error}"));

        var summary = Truncate(function.SummarizeInput(arguments), MaxInputSummaryLength);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        try
        {
            return new(function.ApiName, summary, await function.ExecuteAsync(context, arguments, timeout.Token));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(function.ApiName, summary, OntologyFunctionResult.Failure(
                OntologyFunctionErrorCodes.FunctionTimeout, "The function did not finish in time."));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Never log arguments or results: they contain user data.
            _logger.LogError(exception,
                "Operation {Operation} failed. Function={Function}, RunId={RunId}, ErrorType={ErrorType}",
                "InvokeOntologyFunction", function.ApiName, context.RunId, exception.GetType().Name);
            return new(function.ApiName, summary, OntologyFunctionResult.Failure(
                OntologyFunctionErrorCodes.FunctionFailed, "The function failed unexpectedly."));
        }
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength - 1), "…");
}
