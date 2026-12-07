using Lumora.Core.Infrastructure.Persistence;
using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Lumora.Identity.Platform.Abstractions.Interfaces;
using Lumora.Core.Application.Features.Auth.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class TwoFactorServiceTests
{
    [Fact]
    public async Task Setup_enable_and_signin_challenge_require_a_fresh_authenticator_code()
    {
        var now = new DateTimeOffset(2026, 10, 22, 8, 30, 0, TimeSpan.Zero);
        var tenantId = Guid.NewGuid();
        var user = new UserEntity
        {
            Id = Guid.NewGuid(),
            Email = "user@example.com",
            IsActive = true,
            IsVerified = true
        };
        var repository = CreateUserRepository(user);
        var service = new TwoFactorService(
            repository,
            Stub<IUnitOfWork>((method, _) => method.Name switch
            {
                "SaveChangesAsync" => Task.FromResult(1),
                _ => throw new NotSupportedException(method.Name)
            }),
            new TestSecretProtector(),
            new TestTimeProvider(now));

        var setup = await service.SetupAsync(user.Id, default);
        Assert.True(setup.IsSuccess);
        Assert.StartsWith("otpauth://totp/", setup.Value!.OtpauthUrl);
        var enableCode = CreateCode(setup.Value.Secret, now);

        var enabled = await service.EnableAsync(user.Id, enableCode, default);
        Assert.True(enabled.IsSuccess);
        Assert.True(user.TwoFactorEnabled);
        Assert.Null(user.TwoFactorPendingSecretProtected);

        var challenge = await service.CreateSignInChallengeAsync(user.Id, tenantId, default);
        Assert.True(challenge.IsSuccess);
        Assert.True(challenge.Value!.RequiresTwoFactor);

        var signInCode = CreateCode(setup.Value.Secret, now.AddSeconds(30));
        var invalidCode = signInCode == "000000" ? "000001" : "000000";
        var rejected = await service.VerifySignInAsync(
            challenge.Value.TwoFactorToken,
            invalidCode,
            default);
        Assert.False(rejected.IsSuccess);
        Assert.Equal(1, user.TwoFactorChallengeFailedAttempts);

        var verified = await service.VerifySignInAsync(
            challenge.Value.TwoFactorToken,
            signInCode,
            default);
        Assert.True(verified.IsSuccess);
        Assert.Equal(user.Id, verified.Value!.User.Id);
        Assert.Equal(tenantId, verified.Value.TenantId);
        Assert.Null(user.TwoFactorChallengeHash);

        var replayed = await service.VerifySignInAsync(
            challenge.Value.TwoFactorToken,
            signInCode,
            default);
        Assert.False(replayed.IsSuccess);
    }

    private static IUserRepository CreateUserRepository(UserEntity user) =>
        Stub<IUserRepository>((method, args) => method.Name switch
        {
            "GetByIdAsync" => Task.FromResult(
                (Guid)args![0]! == user.Id ? user : null),
            "Update" => null,
            "GetActiveTwoFactorChallengeAsync" => Task.FromResult(
                GetActiveChallenge(user, (string)args![0]!, (DateTime)args[1]!)),
            "RecordTwoFactorChallengeFailureAsync" => RecordChallengeFailure(
                user,
                (string)args![1]!,
                (int)args[3]!),
            "RecordTwoFactorSetupFailureAsync" => Task.FromResult(0),
            "TryEnableTwoFactorAsync" => TryEnable(
                user,
                (string)args![1]!,
                (DateTime)args[2]!,
                (long)args[3]!),
            "TryConsumeTwoFactorChallengeAsync" => TryConsume(
                user,
                (string)args![1]!,
                (DateTime)args[2]!,
                (long)args[3]!),
            "TryDisableTwoFactorAsync" => Task.FromResult(false),
            _ => throw new NotSupportedException(method.Name)
        });

    private static UserEntity? GetActiveChallenge(UserEntity user, string hash, DateTime now)
    {
        if (user.TwoFactorChallengeHash != hash ||
            user.TwoFactorChallengeExpiresAt <= now ||
            user.TwoFactorChallengeFailedAttempts >= 5 ||
            !user.TwoFactorEnabled ||
            !user.IsActive ||
            !user.IsVerified)
        {
            return null;
        }

        return new UserEntity
        {
            Id = user.Id,
            Email = user.Email,
            FirstName = user.FirstName,
            LastName = user.LastName,
            IsActive = user.IsActive,
            IsVerified = user.IsVerified,
            TwoFactorEnabled = user.TwoFactorEnabled,
            TwoFactorSecretProtected = user.TwoFactorSecretProtected,
            TwoFactorChallengeHash = user.TwoFactorChallengeHash,
            TwoFactorChallengeExpiresAt = user.TwoFactorChallengeExpiresAt,
            TwoFactorChallengeTenantId = user.TwoFactorChallengeTenantId,
            TwoFactorLastAcceptedTimeStep = user.TwoFactorLastAcceptedTimeStep
        };
    }

    private static Task<int> RecordChallengeFailure(
        UserEntity user,
        string hash,
        int maximumAttempts)
    {
        if (user.TwoFactorChallengeHash == hash &&
            user.TwoFactorChallengeFailedAttempts < maximumAttempts)
        {
            user.TwoFactorChallengeFailedAttempts++;
            if (user.TwoFactorChallengeFailedAttempts >= maximumAttempts)
            {
                user.TwoFactorChallengeHash = null;
                user.TwoFactorChallengeExpiresAt = null;
                user.TwoFactorChallengeTenantId = null;
            }
        }

        return Task.FromResult(1);
    }

    private static Task<bool> TryEnable(
        UserEntity user,
        string expectedPendingSecret,
        DateTime now,
        long acceptedTimeStep)
    {
        if (user.TwoFactorEnabled ||
            !user.IsActive ||
            !user.IsVerified ||
            user.TwoFactorPendingSecretProtected != expectedPendingSecret ||
            user.TwoFactorPendingExpiresAt <= now)
        {
            return Task.FromResult(false);
        }

        user.TwoFactorEnabled = true;
        user.TwoFactorSecretProtected = expectedPendingSecret;
        user.TwoFactorPendingSecretProtected = null;
        user.TwoFactorPendingExpiresAt = null;
        user.TwoFactorConfirmedAt = now;
        user.TwoFactorLastAcceptedTimeStep = acceptedTimeStep;
        return Task.FromResult(true);
    }

    private static Task<bool> TryConsume(
        UserEntity user,
        string hash,
        DateTime now,
        long acceptedTimeStep)
    {
        if (user.TwoFactorChallengeHash != hash ||
            user.TwoFactorChallengeExpiresAt <= now ||
            !user.TwoFactorEnabled ||
            !user.IsActive ||
            !user.IsVerified ||
            user.TwoFactorLastAcceptedTimeStep is { } lastAccepted &&
            lastAccepted >= acceptedTimeStep)
        {
            return Task.FromResult(false);
        }

        user.TwoFactorLastAcceptedTimeStep = acceptedTimeStep;
        user.TwoFactorChallengeHash = null;
        user.TwoFactorChallengeExpiresAt = null;
        user.TwoFactorChallengeTenantId = null;
        user.TwoFactorChallengeFailedAttempts = 0;
        return Task.FromResult(true);
    }

    private static string CreateCode(string secret, DateTimeOffset now)
    {
        var key = DecodeBase32(secret);
        var step = now.ToUnixTimeSeconds() / 30;
        Span<byte> counter = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0x0f;
        var binary = ((hash[offset] & 0x7f) << 24) |
            ((hash[offset + 1] & 0xff) << 16) |
            ((hash[offset + 2] & 0xff) << 8) |
            (hash[offset + 3] & 0xff);
        return (binary % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static byte[] DecodeBase32(string value)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        var buffer = 0;
        var bitCount = 0;
        foreach (var character in value)
        {
            buffer = (buffer << 5) | alphabet.IndexOf(character);
            bitCount += 5;
            if (bitCount >= 8)
            {
                bytes.Add((byte)(buffer >> (bitCount - 8)));
                bitCount -= 8;
            }
        }

        return bytes.ToArray();
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var stub = DispatchProxy.Create<T, MethodStub>();
        ((MethodStub)(object)stub).Handler = handler;
        return stub;
    }

    public class MethodStub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } =
            (_, _) => throw new InvalidOperationException("No test handler configured.");

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            Handler(targetMethod ?? throw new InvalidOperationException("No method supplied."), args);
    }

    private sealed class TestSecretProtector : IIdentitySecretProtector
    {
        public string Protect(string secret) => $"protected:{secret}";
        public string Unprotect(string protectedSecret) => protectedSecret["protected:".Length..];
    }

    private sealed class TestTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
