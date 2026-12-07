using Lumora.Core.Application.Features.Auth.Contracts;

namespace Lumora.Core.Api.Features.Auth.ExternalSignIn;

public static class ExternalSignInModes
{
    public const string SignIn = "signin";
    public const string Link = "link";

    public static bool IsKnown(string? mode) => mode is SignIn or Link;
}

/// <summary>What the provider callback hands back to the client, sealed by data protection.</summary>
public sealed record ExternalSignInTicket(
    string Id,
    string Mode,
    Guid? LinkUserId,
    string CodeChallenge,
    ExternalLoginInfo Login);
