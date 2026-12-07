using System.Net;
using Lumora.Core.Api.Middlewares;
using Lumora.Core.Application.Services;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>2026-12-07, before the first production release: per-account sign-in lock and the proxied client address.</summary>
public sealed class ReleaseHardeningTests
{
    [Fact]
    public void Five_wrong_passwords_lock_that_email_for_a_while_and_only_that_email()
    {
        var time = new ManualTime(DateTimeOffset.Parse("2026-12-07T08:00:00Z"));
        var throttle = new SignInThrottle(time);

        for (var attempt = 1; attempt < throttle.MaxFailures; attempt++) throttle.Failed("lan@bikerental.example");
        Assert.Null(throttle.LockedUntil("lan@bikerental.example"));
        throttle.Failed(" LAN@bikerental.example ");
        Assert.NotNull(throttle.LockedUntil("lan@bikerental.example"));
        Assert.Null(throttle.LockedUntil("minh@bikerental.example"));

        time.Advance(throttle.Lockout + TimeSpan.FromSeconds(1));
        Assert.Null(throttle.LockedUntil("lan@bikerental.example"));
        // the next failure starts a new count instead of locking again at once
        throttle.Failed("lan@bikerental.example");
        Assert.Null(throttle.LockedUntil("lan@bikerental.example"));
    }

    [Fact]
    public void A_right_password_clears_the_count_and_old_failures_expire()
    {
        var time = new ManualTime(DateTimeOffset.Parse("2026-12-07T08:00:00Z"));
        var throttle = new SignInThrottle(time);
        for (var attempt = 1; attempt < throttle.MaxFailures; attempt++) throttle.Failed("lan@bikerental.example");
        throttle.Succeeded("lan@bikerental.example");
        throttle.Failed("lan@bikerental.example");
        Assert.Null(throttle.LockedUntil("lan@bikerental.example"));

        for (var attempt = 1; attempt < throttle.MaxFailures; attempt++) throttle.Failed("minh@bikerental.example");
        time.Advance(throttle.Window + TimeSpan.FromSeconds(1));
        throttle.Failed("minh@bikerental.example");
        Assert.Null(throttle.LockedUntil("minh@bikerental.example"));
    }

    [Theory]
    [InlineData("203.0.113.7", "203.0.113.7")]
    [InlineData("198.51.100.1, 203.0.113.7", "203.0.113.7")]
    [InlineData("198.51.100.1, 203.0.113.7:51234", "203.0.113.7")]
    [InlineData("[2001:db8::5]:443", "2001:db8::5")]
    [InlineData("", null)]
    [InlineData("not-an-address", null)]
    public void The_client_is_the_right_most_forwarded_address(string header, string? expected)
    {
        Assert.Equal(expected is null ? null : IPAddress.Parse(expected),
            TrustedProxyClientAddressMiddleware.ClientAddress(header));
    }

    [Theory]
    [InlineData("""{"name":" Repairs North ","userId":"x"}""", "Repairs North")]
    [InlineData("""{"title":"Not a name"}""", null)]
    [InlineData("""{"name":4}""", null)]
    [InlineData("""["name"]""", null)]
    public void The_audit_list_shows_only_the_metadata_name(string json, string? expected)
    {
        using var metadata = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(expected, Lumora.Core.Infrastructure.Features.Audit.Services.AuditLogReader.EntityName(metadata));
        Assert.Null(Lumora.Core.Infrastructure.Features.Audit.Services.AuditLogReader.EntityName(null));
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
