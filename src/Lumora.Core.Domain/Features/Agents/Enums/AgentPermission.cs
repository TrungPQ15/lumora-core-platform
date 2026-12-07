namespace Lumora.Core.Domain.Enums;

/// <summary>
/// What a person or a department may do with one agent (2026-11-27, replacing the Use / Manage / Owner roles): each
/// permission is its own checkbox, like an ontology share. A share always includes Use. The creator holds All.
/// </summary>
[Flags]
public enum AgentPermission
{
    None = 0,
    // Chat with the agent (and see it).
    Use = 1,
    // Edit its setup, knowledge files, functions, sessions and evaluations; archive and restore it.
    Manage = 2,
    // Publish new versions.
    Publish = 4,
    // Delete it.
    Delete = 8,
    // Invite people and departments and change what they may do.
    Share = 16,
    All = Use | Manage | Publish | Delete | Share
}

public static class AgentPermissions
{
    public const string UseName = "AGENT_USE";
    public const string ManageName = "AGENT_MANAGE";
    public const string PublishName = "AGENT_PUBLISH";
    public const string DeleteName = "AGENT_DELETE";
    public const string ShareName = "AGENT_SHARE";

    private static readonly (AgentPermission Flag, string Name)[] ByFlag =
    [
        (AgentPermission.Use, UseName), (AgentPermission.Manage, ManageName), (AgentPermission.Publish, PublishName),
        (AgentPermission.Delete, DeleteName), (AgentPermission.Share, ShareName)
    ];

    public static IReadOnlyList<string> Names(AgentPermission permissions) =>
        ByFlag.Where(item => permissions.HasFlag(item.Flag)).Select(item => item.Name).ToArray();

    /// <summary>Null when a name is unknown.</summary>
    public static AgentPermission? Parse(IEnumerable<string> names)
    {
        var result = AgentPermission.None;
        foreach (var name in names)
        {
            var match = ByFlag.FirstOrDefault(item => item.Name == name);
            if (match.Name is null) return null;
            result |= match.Flag;
        }
        return result;
    }

    public static IReadOnlyCollection<string> KnownNames => ByFlag.Select(item => item.Name).ToArray();

    /// <summary>The earlier roles: Use = chat; Manage = Use, Manage and Publish; Owner = every permission.</summary>
    public static AgentPermission FromRole(AgentMemberRole role) => role switch
    {
        AgentMemberRole.Owner => AgentPermission.All,
        AgentMemberRole.Manage => AgentPermission.Use | AgentPermission.Manage | AgentPermission.Publish,
        _ => AgentPermission.Use
    };

    /// <summary>The closest earlier role, for clients that still read one (null without Use).</summary>
    public static AgentMemberRole? ToRole(AgentPermission permissions) =>
        permissions == AgentPermission.All ? AgentMemberRole.Owner
        : permissions.HasFlag(AgentPermission.Manage) ? AgentMemberRole.Manage
        : permissions.HasFlag(AgentPermission.Use) ? AgentMemberRole.Use
        : null;
}
