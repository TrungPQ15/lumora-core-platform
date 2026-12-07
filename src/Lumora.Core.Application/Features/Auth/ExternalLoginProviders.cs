namespace Lumora.Core.Application.Features.Auth;

/// <summary>Provider ids used in routes, in <c>UserProvider.Provider</c> and by the clients. Never rename them.</summary>
public static class ExternalLoginProviders
{
    public const string Google = "google";
    public const string Facebook = "facebook";
    public const string Microsoft = "microsoft";

    public static readonly IReadOnlyList<string> All = [Google, Facebook, Microsoft];

    public static bool IsKnown(string? provider) =>
        provider is not null && All.Contains(provider, StringComparer.Ordinal);
}
