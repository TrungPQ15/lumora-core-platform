using Lumora.Core.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;

namespace Lumora.Core.Application.Features.Agents.Mappings;

/// <summary>
/// A product function that an administrator assigns to one tenant agent (for example Lumora
/// Language's speaking examiner), with the interaction mode the agent must have.
/// </summary>
public sealed record AgentProductFunction(string Key, AgentInteractionMode RequiredMode);

/// <summary>The product functions registered at startup, in registration order.</summary>
public sealed class AgentProductFunctionCatalog
{
    public AgentProductFunctionCatalog(IEnumerable<AgentProductFunction> functions)
    {
        var modes = new Dictionary<string, AgentInteractionMode>(StringComparer.Ordinal);
        foreach (var function in functions)
        {
            if (!modes.TryAdd(function.Key, function.RequiredMode))
                throw new InvalidOperationException($"The agent product function '{function.Key}' is registered twice.");
        }

        RequiredModes = modes;
    }

    public IReadOnlyDictionary<string, AgentInteractionMode> RequiredModes { get; }

    public bool IsKnown(string? key) => key is not null && RequiredModes.ContainsKey(key);
}

public static class AgentProductFunctionServiceCollectionExtensions
{
    /// <summary>Registers a product function that tenants map to one of their agents.</summary>
    public static IServiceCollection AddAgentProductFunction(
        this IServiceCollection services, string key, AgentInteractionMode requiredMode)
    {
        services.AddSingleton(new AgentProductFunction(key, requiredMode));
        return services;
    }
}
