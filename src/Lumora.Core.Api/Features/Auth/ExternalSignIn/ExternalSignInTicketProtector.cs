using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;

namespace Lumora.Core.Api.Features.Auth.ExternalSignIn;

/// <summary>
/// Seals external sign-in tickets for 3 minutes and opens them only for the client holding the
/// PKCE verifier whose S256 challenge started the flow. A ticket is accepted once per instance.
/// </summary>
public sealed partial class ExternalSignInTicketProtector(
    IDataProtectionProvider dataProtection,
    IMemoryCache cache)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(3);
    private const string Purpose = "Lumora.Core.ExternalSignIn.Ticket.v1";
    private const string ReplayKeyPrefix = "lumora:external-ticket:";

    private readonly ITimeLimitedDataProtector _protector =
        dataProtection.CreateProtector(Purpose).ToTimeLimitedDataProtector();

    public static bool IsValidChallenge(string? challenge) =>
        challenge is not null && ChallengePattern().IsMatch(challenge);

    public static bool IsValidVerifier(string? verifier) =>
        verifier is not null && VerifierPattern().IsMatch(verifier);

    public string Protect(ExternalSignInTicket ticket) =>
        _protector.Protect(JsonSerializer.Serialize(ticket), Lifetime);

    /// <summary>The ticket, or null when it is expired, tampered with, replayed, of another mode, or the verifier does not match.</summary>
    public ExternalSignInTicket? Open(string? protectedTicket, string? codeVerifier, string expectedMode)
    {
        if (string.IsNullOrWhiteSpace(protectedTicket) || protectedTicket.Length > 8192 || !IsValidVerifier(codeVerifier))
            return null;

        ExternalSignInTicket? ticket;
        try
        {
            ticket = JsonSerializer.Deserialize<ExternalSignInTicket>(_protector.Unprotect(protectedTicket));
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException or FormatException)
        {
            return null;
        }

        if (ticket is null || ticket.Mode != expectedMode || !MatchesChallenge(codeVerifier!, ticket.CodeChallenge))
            return null;

        var replayKey = ReplayKeyPrefix + ticket.Id;
        if (cache.TryGetValue(replayKey, out _)) return null;
        cache.Set(replayKey, true, Lifetime);
        return ticket;
    }

    public static string ChallengeFor(string codeVerifier) =>
        WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));

    private static bool MatchesChallenge(string codeVerifier, string expectedChallenge) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(ChallengeFor(codeVerifier)),
            Encoding.ASCII.GetBytes(expectedChallenge));

    // RFC 7636: the S256 challenge is 43 base64url characters; the verifier is 43–128 unreserved characters.
    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")]
    private static partial Regex ChallengePattern();

    [GeneratedRegex("^[A-Za-z0-9._~-]{43,128}$")]
    private static partial Regex VerifierPattern();
}
