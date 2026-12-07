namespace Lumora.Core.Domain.Enums;

/// <summary>Where an invitation stands; derived when read, never stored.</summary>
public enum UserInvitationStatus
{
    /// <summary>The link is valid and the email is not a member yet.</summary>
    Pending,
    /// <summary>The recipient joined through the invitation link.</summary>
    Accepted,
    /// <summary>The link expired and the email is not a member.</summary>
    Expired,
    /// <summary>The email is an active member without using the link (own sign-up, provider sign-in or another invitation).</summary>
    Joined
}
