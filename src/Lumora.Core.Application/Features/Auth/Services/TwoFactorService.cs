using System.Security.Cryptography;
using System.Text;
using Lumora.Identity.Platform.Abstractions.Interfaces;
using Lumora.Identity.Platform.Core;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Auth.Services;

public sealed class TwoFactorService(
    IUserRepository userRepository,
    IUnitOfWork unitOfWork,
    IIdentitySecretProtector secretProtector,
    TimeProvider timeProvider) : ITwoFactorService
{
    private static readonly TimeSpan SetupLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(5);
    private const int MaximumVerificationAttempts = 5;
    private const int AllowedTimeStepDrift = 1;
    private const string Issuer = "Lumora Language";

    public async Task<Result<TwoFactorStatusResponse>> GetStatusAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var user = await userRepository.GetByIdAsync(userId, cancellationToken);
        return user is null
            ? Result<TwoFactorStatusResponse>.Failure(UserErrors.NotFound)
            : Result<TwoFactorStatusResponse>.Success(
                new TwoFactorStatusResponse(user.TwoFactorEnabled, user.TwoFactorConfirmedAt));
    }

    public async Task<Result<TwoFactorSetupResponse>> SetupAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var user = await userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null || !user.IsActive || !user.IsVerified)
        {
            return Result<TwoFactorSetupResponse>.Failure(UserErrors.NotFound);
        }

        if (user.TwoFactorEnabled)
        {
            return Result<TwoFactorSetupResponse>.Failure(AuthErrors.TwoFactorAlreadyEnabled);
        }

        var secret = TotpAuthenticator.CreateSecret();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var expiresAt = now.Add(SetupLifetime);
        user.TwoFactorPendingSecretProtected = secretProtector.Protect(secret);
        user.TwoFactorPendingExpiresAt = expiresAt;
        user.TwoFactorSetupFailedAttempts = 0;
        userRepository.Update(user);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<TwoFactorSetupResponse>.Success(new TwoFactorSetupResponse(
            secret,
            TotpAuthenticator.CreateProvisioningUri(Issuer, user.Email, secret),
            expiresAt));
    }

    public async Task<Result<TwoFactorStatusResponse>> EnableAsync(
        Guid userId,
        string code,
        CancellationToken cancellationToken)
    {
        if (!IsSixDigitCode(code))
        {
            return InvalidCode<TwoFactorStatusResponse>();
        }

        var user = await userRepository.GetByIdAsync(userId, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (user is null ||
            !user.IsActive ||
            !user.IsVerified ||
            user.TwoFactorPendingSecretProtected is null ||
            user.TwoFactorPendingExpiresAt is null ||
            user.TwoFactorPendingExpiresAt <= now ||
            user.TwoFactorSetupFailedAttempts >= MaximumVerificationAttempts)
        {
            return InvalidCode<TwoFactorStatusResponse>();
        }

        var secret = secretProtector.Unprotect(user.TwoFactorPendingSecretProtected);
        if (!TotpAuthenticator.TryVerify(
                secret,
                code,
                new DateTimeOffset(now, TimeSpan.Zero),
                AllowedTimeStepDrift,
                out var acceptedTimeStep))
        {
            await userRepository.RecordTwoFactorSetupFailureAsync(
                userId,
                now,
                MaximumVerificationAttempts,
                cancellationToken);
            return InvalidCode<TwoFactorStatusResponse>();
        }

        if (!await userRepository.TryEnableTwoFactorAsync(
                userId,
                user.TwoFactorPendingSecretProtected,
                now,
                acceptedTimeStep,
                cancellationToken))
        {
            return InvalidCode<TwoFactorStatusResponse>();
        }

        return Result<TwoFactorStatusResponse>.Success(
            new TwoFactorStatusResponse(true, now));
    }

    public async Task<Result<TwoFactorStatusResponse>> DisableAsync(
        Guid userId,
        string code,
        CancellationToken cancellationToken)
    {
        if (!IsSixDigitCode(code))
        {
            return InvalidCode<TwoFactorStatusResponse>();
        }

        var user = await userRepository.GetByIdAsync(userId, cancellationToken);
        if (user?.TwoFactorEnabled != true ||
            !user.IsActive ||
            !user.IsVerified ||
            user.TwoFactorSecretProtected is null)
        {
            return InvalidCode<TwoFactorStatusResponse>();
        }

        var now = timeProvider.GetUtcNow();
        var secret = secretProtector.Unprotect(user.TwoFactorSecretProtected);
        if (!TotpAuthenticator.TryVerify(
                secret,
                code,
                now,
                AllowedTimeStepDrift,
                out var acceptedTimeStep) ||
            !await userRepository.TryDisableTwoFactorAsync(
                userId,
                acceptedTimeStep,
                cancellationToken))
        {
            return InvalidCode<TwoFactorStatusResponse>();
        }

        return Result<TwoFactorStatusResponse>.Success(new TwoFactorStatusResponse(false, null));
    }

    public async Task<Result<TwoFactorChallengeResponse>> CreateSignInChallengeAsync(
        Guid userId,
        Guid? tenantId,
        CancellationToken cancellationToken)
    {
        var user = await userRepository.GetByIdAsync(userId, cancellationToken);
        if (user?.TwoFactorEnabled != true || !user.IsActive || !user.IsVerified)
        {
            return Result<TwoFactorChallengeResponse>.Failure(AuthErrors.TwoFactorCodeInvalid);
        }

        var token = CreateChallengeToken();
        var expiresAt = timeProvider.GetUtcNow().UtcDateTime.Add(ChallengeLifetime);
        user.TwoFactorChallengeHash = HashChallengeToken(token);
        user.TwoFactorChallengeExpiresAt = expiresAt;
        user.TwoFactorChallengeTenantId = tenantId;
        user.TwoFactorChallengeFailedAttempts = 0;
        userRepository.Update(user);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<TwoFactorChallengeResponse>.Success(
            new TwoFactorChallengeResponse(true, token, expiresAt));
    }

    public async Task<Result<TwoFactorSignInResponse>> VerifySignInAsync(
        string twoFactorToken,
        string code,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(twoFactorToken) || !IsSixDigitCode(code))
        {
            return InvalidCode<TwoFactorSignInResponse>();
        }

        var hash = HashChallengeToken(twoFactorToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var user = await userRepository.GetActiveTwoFactorChallengeAsync(
            hash,
            now,
            cancellationToken);
        if (user?.TwoFactorSecretProtected is null)
        {
            return InvalidCode<TwoFactorSignInResponse>();
        }

        var secret = secretProtector.Unprotect(user.TwoFactorSecretProtected);
        if (!TotpAuthenticator.TryVerify(
                secret,
                code,
                new DateTimeOffset(now, TimeSpan.Zero),
                AllowedTimeStepDrift,
                out var acceptedTimeStep))
        {
            await userRepository.RecordTwoFactorChallengeFailureAsync(
                user.Id,
                hash,
                now,
                MaximumVerificationAttempts,
                cancellationToken);
            return InvalidCode<TwoFactorSignInResponse>();
        }

        if (!await userRepository.TryConsumeTwoFactorChallengeAsync(
                user.Id,
                hash,
                now,
                acceptedTimeStep,
                cancellationToken))
        {
            return InvalidCode<TwoFactorSignInResponse>();
        }

        return Result<TwoFactorSignInResponse>.Success(new TwoFactorSignInResponse(
            ToUserResponse(user),
            user.TwoFactorChallengeTenantId));
    }

    private static bool IsSixDigitCode(string? code) =>
        code is { Length: 6 } && code.All(character => character is >= '0' and <= '9');

    private static string CreateChallengeToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static string HashChallengeToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static UserResponse ToUserResponse(UserEntity user) =>
        new(user.Email, user.FirstName, user.LastName, user.Id);

    private static Result<T> InvalidCode<T>() =>
        Result<T>.Failure(AuthErrors.TwoFactorCodeInvalid);
}
