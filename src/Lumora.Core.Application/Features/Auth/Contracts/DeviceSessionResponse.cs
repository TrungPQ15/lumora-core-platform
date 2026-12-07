namespace Lumora.Core.Application.DTOs;

/// <summary>An account-owned browser session, without credentials or raw user-agent data.</summary>
public sealed record DeviceSessionResponse(
    Guid Id,
    string DeviceName,
    bool IsTrusted,
    bool IsCurrent,
    bool CanTrust,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastSeenAt,
    DateTimeOffset ExpiresAt);
