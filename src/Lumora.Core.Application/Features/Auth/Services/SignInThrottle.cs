using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Application.Services;

/// <summary>
/// Locks one email's password sign-in for a while after repeated wrong passwords (2026-12-07, before the first
/// production release). The per-IP limit alone lets many addresses guess one account's password and locks out a whole
/// office behind one IP; this counts per account instead. It is kept in memory: a restart or a second API instance
/// starts the count again, which still caps guessing at a few tries per minute per instance.
/// </summary>
public interface ISignInThrottle
{
    /// <summary>When the email may try again, or null when it is not locked.</summary>
    DateTimeOffset? LockedUntil(string email);
    void Failed(string email);
    void Succeeded(string email);
}

/// <summary>Configuration section <c>Auth:SignInLock</c>; the defaults suit most workspaces.</summary>
public sealed class SignInLockOptions
{
    public const string SectionName = "Auth:SignInLock";
    /// <summary>Wrong passwords for one email, within <see cref="WindowMinutes"/>, that lock it.</summary>
    public int MaxFailures { get; set; } = 5;
    public int WindowMinutes { get; set; } = 15;
    public int LockoutMinutes { get; set; } = 15;
}

public sealed class SignInThrottle(TimeProvider time, IOptions<SignInLockOptions>? options = null) : ISignInThrottle
{
    private readonly SignInLockOptions _settings = options?.Value ?? new SignInLockOptions();
    public int MaxFailures => Math.Max(1, _settings.MaxFailures);
    public TimeSpan Window => TimeSpan.FromMinutes(Math.Max(1, _settings.WindowMinutes));
    public TimeSpan Lockout => TimeSpan.FromMinutes(Math.Max(1, _settings.LockoutMinutes));
    // Past this many tracked emails, expired entries are swept so a flood of made-up addresses cannot grow memory.
    private const int SweepAbove = 10_000;

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public DateTimeOffset? LockedUntil(string email)
    {
        var now = time.GetUtcNow();
        return _entries.TryGetValue(Key(email), out var entry) && entry.LockedUntil is { } until && until > now
            ? until
            : null;
    }

    public void Failed(string email)
    {
        var now = time.GetUtcNow();
        if (_entries.Count > SweepAbove) Sweep(now);
        _entries.AddOrUpdate(Key(email),
            _ => new Entry(1, now, null),
            (_, entry) =>
            {
                // A new window starts once the old one (or a finished lockout) is over.
                if (now - entry.FirstFailure > Window || entry.LockedUntil is { } ended && ended <= now)
                    return new Entry(1, now, null);
                var failures = entry.Failures + 1;
                return new Entry(failures, entry.FirstFailure, failures >= MaxFailures ? now + Lockout : null);
            });
    }

    public void Succeeded(string email) => _entries.TryRemove(Key(email), out _);

    private void Sweep(DateTimeOffset now)
    {
        foreach (var (key, entry) in _entries)
            if (now - entry.FirstFailure > Window && (entry.LockedUntil is not { } until || until <= now))
                _entries.TryRemove(key, out _);
    }

    private static string Key(string email) => email.Trim().ToUpperInvariant();

    private sealed record Entry(int Failures, DateTimeOffset FirstFailure, DateTimeOffset? LockedUntil);
}
