namespace Lumora.Core.Domain.Constants;

/// <summary>Seeded roles; their IDs never change.</summary>
public static class DefaultRoles
{
    /// <summary>The platform role: every platform permission, given to the account.</summary>
    public const int SuperAdminId = 1;
    public const string SuperAdmin = "SuperAdmin";

    /// <summary>Built-in tenant role given to everyone who joins a tenant.</summary>
    public const int MemberId = 2;
    public const string Member = "Member";

    /// <summary>Built-in tenant role with every tenant permission; the creator of a tenant gets it there.</summary>
    public const int OwnerId = 3;
    public const string Owner = "Owner";

    /// <summary>Built-in tenant role with every tenant permission except editing roles.</summary>
    public const int AdminId = 4;
    public const string Admin = "Admin";
}
