using System.Security.Cryptography;
using System.Text;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Configurations;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Application.Features.Auth.Services;

/// <summary>Configuration section <c>Auth:DeviceTrust</c>.</summary>
public sealed class DeviceTrustOptions
{
    public const string SectionName = "Auth:DeviceTrust";
    public const int DefaultIdleDays = 30;
    /// <summary>Days a trusted browser stays signed in without use; each session refresh starts the count again.</summary>
    public int IdleDays { get; set; } = DefaultIdleDays;
}

/// <summary>What the web says about trusted browsers (the count comes from the server's settings).</summary>
public sealed record DeviceTrustSettingsResponse(int IdleDays);

public sealed class DeviceSessionService(
    IDeviceSessionRepository sessions,
    IUserRepository users,
    IUnitOfWork unitOfWork,
    IOptions<JwtOptions> options,
    TimeProvider timeProvider,
    IOptions<DeviceTrustOptions>? trust = null) : IDeviceSessionService
{
    /// <summary>Days a trusted browser stays signed in without use (<c>Auth:DeviceTrust:IdleDays</c>, 1 to 365).</summary>
    public int TrustedIdleDays { get; } = Math.Clamp(trust?.Value.IdleDays ?? DeviceTrustOptions.DefaultIdleDays, 1, 365);
    private static readonly TimeSpan TrustConfirmationWindow = TimeSpan.FromMinutes(10);
    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    public async Task<DeviceSessionCredentials> CreateAsync(
        Guid userId, string? userAgent, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(userId, cancellationToken)
            ?? throw new InvalidOperationException("The session account is unavailable.");
        if (!user.IsActive || !user.IsVerified)
            throw new InvalidOperationException("The session account is inactive.");

        var now = Now;
        var token = NewToken();
        var session = new DeviceSessionEntity
        {
            UserId = userId,
            CredentialHash = Hash(user.PasswordHash ?? string.Empty),
            RefreshTokenHash = Hash(token),
            DeviceName = DescribeDevice(userAgent),
            CreatedAt = now,
            AuthenticatedAt = now,
            LastSeenAt = now,
            ExpiresAt = now.AddDays(options.Value.RefreshTokenExpireDays)
        };
        await sessions.AddAsync(session, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new(session, token);
    }

    public async Task<DeviceSessionEntity?> FindByRefreshAsync(string token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 256) return null;
        var session = await sessions.FindByRefreshHashAsync(Hash(token), cancellationToken);
        return session is not null && Valid(session, Now) ? session : null;
    }

    public async Task<DeviceSessionCredentials?> RotateAsync(
        DeviceSessionEntity session, string token, CancellationToken cancellationToken)
    {
        var now = Now;
        if (!Valid(session, now)) return null;
        var next = NewToken();
        var expiresAt = session.IsTrusted ? now.AddDays(TrustedIdleDays) : session.ExpiresAt;
        if (!await sessions.RotateAsync(session.Id, Hash(token), Hash(next), now, expiresAt, cancellationToken))
            return null;
        session.RefreshTokenHash = Hash(next);
        session.LastSeenAt = now;
        session.ExpiresAt = expiresAt;
        return new(session, next);
    }

    public async Task<bool> IsActiveAsync(Guid id, Guid userId, CancellationToken cancellationToken)
    {
        var session = await sessions.GetAsync(id, userId, cancellationToken);
        return session is not null && Valid(session, Now);
    }

    public async Task<IReadOnlyList<DeviceSessionResponse>> ListAsync(
        Guid userId, Guid? currentId, CancellationToken cancellationToken)
    {
        var now = Now;
        var result = await sessions.ListAsync(userId, now, cancellationToken);
        return result.Where(session => Valid(session, now)).Select(session => new DeviceSessionResponse(
            session.Id, session.DeviceName, session.IsTrusted, session.Id == currentId,
            session.Id == currentId && !session.IsTrusted && now - session.AuthenticatedAt <= TrustConfirmationWindow,
            new(session.CreatedAt, TimeSpan.Zero), new(session.LastSeenAt, TimeSpan.Zero),
            new(session.ExpiresAt, TimeSpan.Zero))).ToArray();
    }

    public async Task<Result<DeviceSessionEntity>> TrustAsync(
        Guid id, Guid userId, string refreshToken, CancellationToken cancellationToken)
    {
        var session = await sessions.GetAsync(id, userId, cancellationToken);
        var now = Now;
        if (session is null || !Valid(session, now) || session.RefreshTokenHash != Hash(refreshToken))
            return Result<DeviceSessionEntity>.Failure(AuthErrors.DeviceSessionInvalid);
        if (now - session.AuthenticatedAt > TrustConfirmationWindow)
            return Result<DeviceSessionEntity>.Failure(AuthErrors.ReauthenticationRequired);
        var expiresAt = now.AddDays(TrustedIdleDays);
        if (!await sessions.TrustAsync(id, userId, now, expiresAt, cancellationToken))
            return Result<DeviceSessionEntity>.Failure(AuthErrors.DeviceSessionInvalid);
        session.IsTrusted = true;
        session.ExpiresAt = expiresAt;
        return Result<DeviceSessionEntity>.Success(session);
    }

    public async Task<bool> RevokeAsync(
        Guid userId, Guid? id, Guid? exceptId, CancellationToken cancellationToken) =>
        await sessions.RevokeAsync(userId, id, exceptId, Now, cancellationToken) > 0;

    private static bool Valid(DeviceSessionEntity session, DateTime now) =>
        session.RevokedAt is null && session.ExpiresAt > now &&
        session.User.IsActive && session.User.IsVerified &&
        session.CredentialHash == Hash(session.User.PasswordHash ?? string.Empty);

    private static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(64));
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string DescribeDevice(string? userAgent)
    {
        var agent = userAgent ?? string.Empty;
        var browser = agent.Contains("Edg/", StringComparison.Ordinal) ? "Edge"
            : agent.Contains("Firefox/", StringComparison.Ordinal) ? "Firefox"
            : agent.Contains("Chrome/", StringComparison.Ordinal) ? "Chrome"
            : agent.Contains("Safari/", StringComparison.Ordinal) ? "Safari" : "Browser";
        var os = agent.Contains("Android", StringComparison.Ordinal) ? "Android"
            : agent.Contains("iPhone", StringComparison.Ordinal) || agent.Contains("iPad", StringComparison.Ordinal) ? "iOS"
            : agent.Contains("Windows", StringComparison.Ordinal) ? "Windows"
            : agent.Contains("Macintosh", StringComparison.Ordinal) ? "macOS"
            : agent.Contains("Linux", StringComparison.Ordinal) ? "Linux" : "Unknown OS";
        return $"{browser} / {os}";
    }
}
