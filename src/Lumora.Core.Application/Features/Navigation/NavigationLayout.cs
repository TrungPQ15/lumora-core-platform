using System.Text.Json;
using System.Text.RegularExpressions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Navigation;

/// <summary>
/// A menu group: a custom <paramref name="Label"/> (written by the administrator) or a <paramref name="LabelKey"/> (a
/// message of the web app, for the default groups), and the menu addresses it holds, such as "/users". Addresses the
/// web app does not know, or the viewer may not open, are skipped there.
/// </summary>
public sealed record NavigationGroup(string Id, string? Label, string? LabelKey, IReadOnlyList<string> Hrefs);

/// <summary>The tenant's groups (null: the default layout), and when and by whom they were last saved.</summary>
public sealed record NavigationLayoutResponse(IReadOnlyList<NavigationGroup>? Groups, DateTime? UpdatedAt, string? UpdatedByName = null);

/// <summary>Null groups go back to the default layout; an empty list shows the menu without groups.</summary>
public sealed record UpdateNavigationLayoutRequest(IReadOnlyList<NavigationGroup>? Groups);

public static class NavigationLayoutErrors
{
    public static readonly AppError TenantRequired = new("NAVIGATION_LAYOUT_TENANT_REQUIRED", "Choose a workspace first.", ErrorType.Validation);

    public static AppError Invalid(string message) => new(ErrorCode.VALIDATION_ERROR, message, ErrorType.Validation);
    public static AppError Invalid(string code, string message, params (string Name, object? Value)[] values) =>
        AppError.Validation(code, message, values);
}

public interface INavigationLayoutService
{
    Task<NavigationLayoutResponse> GetAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<Result<NavigationLayoutResponse>> UpdateAsync(Guid tenantId, Guid userId, UpdateNavigationLayoutRequest request,
        CancellationToken cancellationToken);
}

public sealed partial class NavigationLayoutService(ITenantNavigationLayoutRepository layouts, IUserRepository users) : INavigationLayoutService
{
    public const int MaxGroups = 20;
    public const int MaxLabelLength = 40;
    public const int MaxHrefsPerGroup = 40;
    private const int MaxHrefLength = 200;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<NavigationLayoutResponse> GetAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var layout = await layouts.GetAsync(tenantId, cancellationToken);
        return layout is null
            ? new(null, null)
            : new(JsonSerializer.Deserialize<List<NavigationGroup>>(layout.GroupsJson, Json) ?? [], layout.UpdatedAt,
                await NameAsync(layout.UpdatedByUserId, cancellationToken));
    }

    public async Task<Result<NavigationLayoutResponse>> UpdateAsync(Guid tenantId, Guid userId,
        UpdateNavigationLayoutRequest request, CancellationToken cancellationToken)
    {
        var layout = await layouts.GetAsync(tenantId, cancellationToken);
        if (request.Groups is null)
        {
            if (layout is not null)
            {
                layouts.Remove(layout);
                await layouts.SaveChangesAsync(cancellationToken);
            }
            return Result<NavigationLayoutResponse>.Success(new(null, null));
        }

        var (groups, error) = Normalize(request.Groups);
        if (error is not null) return Result<NavigationLayoutResponse>.Failure(error);
        if (layout is null)
        {
            layout = new TenantNavigationLayoutEntity { TenantId = tenantId };
            layouts.Add(layout);
        }
        layout.GroupsJson = JsonSerializer.Serialize(groups, Json);
        layout.UpdatedAt = DateTime.UtcNow;
        layout.UpdatedByUserId = userId;
        await layouts.SaveChangesAsync(cancellationToken);
        return Result<NavigationLayoutResponse>.Success(new(groups, layout.UpdatedAt, await NameAsync(userId, cancellationToken)));
    }

    private async Task<string?> NameAsync(Guid? userId, CancellationToken cancellationToken) =>
        userId is Guid id && await users.GetByIdAsync(id, cancellationToken) is { } user
            ? string.IsNullOrWhiteSpace(user.FullName) ? user.Email : user.FullName
            : null;

    // Trims labels, drops empty addresses and checks the limits: unique ids, a name for every group, each address in at
    // most one group.
    public static (IReadOnlyList<NavigationGroup> Groups, AppError? Error) Normalize(IReadOnlyList<NavigationGroup> input)
    {
        if (input.Count > MaxGroups) return ([], NavigationLayoutErrors.Invalid("NAVIGATION_TOO_MANY_GROUPS", $"A menu can have at most {MaxGroups} groups.", ("max", MaxGroups)));
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<NavigationGroup>();
        foreach (var group in input)
        {
            if (group is null || !GroupId().IsMatch(group.Id ?? "") || !ids.Add(group.Id!))
                return ([], NavigationLayoutErrors.Invalid("NAVIGATION_GROUP_ID_INVALID", "Every group needs its own id (letters, digits and dashes)."));
            var label = string.IsNullOrWhiteSpace(group.Label) ? null : group.Label.Trim();
            var labelKey = string.IsNullOrWhiteSpace(group.LabelKey) ? null : group.LabelKey.Trim();
            if (label is null && labelKey is null) return ([], NavigationLayoutErrors.Invalid("NAVIGATION_GROUP_NAME_REQUIRED", "Every group needs a name."));
            if (label?.Length > MaxLabelLength)
                return ([], NavigationLayoutErrors.Invalid("NAVIGATION_GROUP_NAME_TOO_LONG", $"A group name can have at most {MaxLabelLength} characters.", ("max", MaxLabelLength)));
            if (labelKey is not null && !MessageKey().IsMatch(labelKey))
                return ([], NavigationLayoutErrors.Invalid("NAVIGATION_GROUP_NAME_UNKNOWN", "Unknown group name."));
            var hrefs = (group.Hrefs ?? []).Where(href => !string.IsNullOrWhiteSpace(href)).Select(href => href.Trim()).ToList();
            if (hrefs.Count == 0) return ([], NavigationLayoutErrors.Invalid("NAVIGATION_GROUP_EMPTY", "Every group needs at least one page."));
            if (hrefs.Count > MaxHrefsPerGroup)
                return ([], NavigationLayoutErrors.Invalid("NAVIGATION_GROUP_TOO_MANY_PAGES", $"A group can hold at most {MaxHrefsPerGroup} pages.", ("max", MaxHrefsPerGroup)));
            foreach (var href in hrefs)
            {
                if (href.Length > MaxHrefLength || !href.StartsWith('/') || href.StartsWith("//", StringComparison.Ordinal))
                    return ([], NavigationLayoutErrors.Invalid("NAVIGATION_PAGE_ADDRESS_INVALID", "A page address must start with one \"/\"."));
                if (!placed.Add(href)) return ([], NavigationLayoutErrors.Invalid("NAVIGATION_PAGE_IN_TWO_GROUPS", "A page can be in one group only."));
            }
            result.Add(new(group.Id!, label, label is null ? labelKey : null, hrefs));
        }
        return (result, null);
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,39}$")]
    private static partial Regex GroupId();

    [GeneratedRegex("^nav\\.group\\.[A-Za-z0-9]{1,40}$")]
    private static partial Regex MessageKey();
}
