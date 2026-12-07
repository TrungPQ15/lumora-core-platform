using System.Text.RegularExpressions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Plugins;

/// <summary>
/// Phase 22: the plugin catalog. Workspace administrators read the enabled entries to add plugins; platform administrators
/// (CAN_MANAGE_PLUGIN_CATALOG) add, change, hide and remove entries. Removing an entry leaves the workspaces' plugins alone.
/// </summary>
public interface IAgentPluginCatalogService
{
    Task<AgentPluginCatalogResponse> ListForWorkspaceAsync(CancellationToken cancellationToken);
    Task<AgentPluginCatalogAdminResponse> ListAsync(CancellationToken cancellationToken);
    Task<Result<AgentPluginCatalogItemResponse>> CreateAsync(SaveAgentPluginCatalogEntryRequest request, CancellationToken cancellationToken);
    Task<Result<AgentPluginCatalogItemResponse>> UpdateAsync(Guid id, SaveAgentPluginCatalogEntryRequest request, CancellationToken cancellationToken);
    Task<Result<bool>> DeleteAsync(Guid id, CancellationToken cancellationToken);
}

public static class AgentPluginCatalogErrors
{
    public static readonly AppError NotFound = new("AGENT_PLUGIN_CATALOG_NOT_FOUND", "The catalog entry was not found.", ErrorType.NotFound);
    public static readonly AppError InvalidKey = new("AGENT_PLUGIN_CATALOG_INVALID_KEY",
        "The key must start with a lowercase letter and use only lowercase letters, digits and '_' (at most 40).", ErrorType.Validation);
    public static readonly AppError KeyTaken = new("AGENT_PLUGIN_CATALOG_KEY_TAKEN", "Another catalog entry uses this key.", ErrorType.Conflict);
    public static readonly AppError InvalidDetails = new("AGENT_PLUGIN_CATALOG_INVALID_DETAILS",
        "Give a name (at most 100 characters), a public https server address, a publisher of at most 100 characters, a category " +
        "of at most 40, a description of at most 500 and, optionally, a public https icon address.", ErrorType.Validation);
    public static readonly AppError InvalidSignIn = new("AGENT_PLUGIN_CATALOG_INVALID_SIGN_IN",
        "Choose how people sign in. Scopes (at most 1,000 characters) and a sign-in app name (lowercase letters, digits, '_' or " +
        "'-', at most 40) apply only when each person signs in.", ErrorType.Validation);
}

public sealed partial class AgentPluginCatalogService(IAgentPluginCatalogRepository catalog, IAgentPluginSignIn? signIn = null)
    : IAgentPluginCatalogService
{
    public async Task<AgentPluginCatalogResponse> ListForWorkspaceAsync(CancellationToken cancellationToken) =>
        new((await catalog.ListAsync(true, cancellationToken)).Select(entry => new AgentPluginCatalogEntry(entry.Key, entry.Name,
                entry.Publisher, entry.Category, entry.ServerUrl, entry.Description, entry.AuthMode, entry.AppName is not null, entry.Scopes,
                entry.AppName, entry.IconUrl)).ToArray(),
            signIn?.RedirectUri, signIn?.AppNames ?? []);

    public async Task<AgentPluginCatalogAdminResponse> ListAsync(CancellationToken cancellationToken) =>
        new((await catalog.ListAsync(false, cancellationToken)).Select(Map).ToArray(), signIn?.RedirectUri, signIn?.AppNames ?? []);

    public async Task<Result<AgentPluginCatalogItemResponse>> CreateAsync(SaveAgentPluginCatalogEntryRequest request,
        CancellationToken cancellationToken)
    {
        var entry = new AgentPluginCatalogEntryEntity();
        if (await ApplyAsync(entry, request, null, cancellationToken) is { } error) return Result<AgentPluginCatalogItemResponse>.Failure(error);
        catalog.Add(entry);
        await catalog.SaveChangesAsync(cancellationToken);
        return Result<AgentPluginCatalogItemResponse>.Success(Map(entry));
    }

    public async Task<Result<AgentPluginCatalogItemResponse>> UpdateAsync(Guid id, SaveAgentPluginCatalogEntryRequest request,
        CancellationToken cancellationToken)
    {
        if (await catalog.GetAsync(id, cancellationToken) is not { } entry)
            return Result<AgentPluginCatalogItemResponse>.Failure(AgentPluginCatalogErrors.NotFound);
        if (await ApplyAsync(entry, request, id, cancellationToken) is { } error) return Result<AgentPluginCatalogItemResponse>.Failure(error);
        entry.UpdatedAt = DateTime.UtcNow;
        await catalog.SaveChangesAsync(cancellationToken);
        return Result<AgentPluginCatalogItemResponse>.Success(Map(entry));
    }

    public async Task<Result<bool>> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await catalog.GetAsync(id, cancellationToken) is not { } entry) return Result<bool>.Failure(AgentPluginCatalogErrors.NotFound);
        catalog.Remove(entry);
        await catalog.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    private async Task<AppError?> ApplyAsync(AgentPluginCatalogEntryEntity entry, SaveAgentPluginCatalogEntryRequest request, Guid? id,
        CancellationToken cancellationToken)
    {
        var key = request.Key?.Trim() ?? "";
        if (!Key().IsMatch(key)) return AgentPluginCatalogErrors.InvalidKey;
        if (await catalog.KeyExistsAsync(key, id, cancellationToken)) return AgentPluginCatalogErrors.KeyTaken;
        var name = request.Name?.Trim() ?? "";
        var url = request.ServerUrl?.Trim() ?? "";
        var publisher = request.Publisher?.Trim() ?? "";
        var category = request.Category?.Trim() ?? "";
        var description = request.Description?.Trim() ?? "";
        var icon = request.IconUrl?.Trim() ?? "";
        if (name.Length is 0 or > AgentConnectorLimits.MaxNameLength || url.Length > AgentConnectorLimits.MaxUrlLength ||
            !AgentConnectorService.IsPublicHttpsUrl(url) || publisher.Length > 100 || category.Length > 40 ||
            description.Length > AgentConnectorLimits.MaxDescriptionLength ||
            (icon.Length > 0 && (icon.Length > AgentConnectorLimits.MaxUrlLength || !AgentConnectorService.IsPublicHttpsUrl(icon))))
            return AgentPluginCatalogErrors.InvalidDetails;
        if (!Enum.IsDefined(request.AuthMode)) return AgentPluginCatalogErrors.InvalidSignIn;
        var personal = request.AuthMode == AgentConnectorAuthMode.Personal;
        var scopes = string.Join(' ', (request.Scopes ?? "").Split(' ', '\n', '\r', '\t').Where(scope => scope.Length > 0));
        var appName = request.AppName?.Trim().ToLowerInvariant() ?? "";
        if (scopes.Length > 1000 || scopes.Any(char.IsControl) || (appName.Length > 0 && !AppName().IsMatch(appName)) ||
            (!personal && (scopes.Length > 0 || appName.Length > 0)))
            return AgentPluginCatalogErrors.InvalidSignIn;

        entry.Key = key;
        entry.Name = name;
        entry.ServerUrl = url;
        entry.Publisher = publisher;
        entry.Category = category;
        entry.Description = description;
        entry.AuthMode = request.AuthMode;
        entry.Scopes = scopes.Length == 0 ? null : scopes;
        entry.AppName = appName.Length == 0 ? null : appName;
        entry.IconUrl = icon.Length == 0 ? null : icon;
        entry.IsEnabled = request.IsEnabled;
        return null;
    }

    private AgentPluginCatalogItemResponse Map(AgentPluginCatalogEntryEntity entry) =>
        new(entry.Id, entry.Key, entry.Name, entry.Publisher, entry.Category, entry.ServerUrl, entry.Description, entry.AuthMode, entry.Scopes,
            entry.AppName, entry.AppName is { } app && signIn?.HasApp(app) == true, entry.IconUrl, entry.IsEnabled, entry.CreatedAt,
            entry.UpdatedAt);

    [GeneratedRegex("^[a-z][a-z0-9_]{0,39}$")]
    private static partial Regex Key();

    [GeneratedRegex("^[a-z][a-z0-9_-]{0,39}$")]
    private static partial Regex AppName();
}
