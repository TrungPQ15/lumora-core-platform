using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Features.Auth.Interfaces;

public interface ITwoFactorService
{
    Task<Result<TwoFactorStatusResponse>> GetStatusAsync(
        Guid userId,
        CancellationToken cancellationToken);
    Task<Result<TwoFactorSetupResponse>> SetupAsync(
        Guid userId,
        CancellationToken cancellationToken);
    Task<Result<TwoFactorStatusResponse>> EnableAsync(
        Guid userId,
        string code,
        CancellationToken cancellationToken);
    Task<Result<TwoFactorStatusResponse>> DisableAsync(
        Guid userId,
        string code,
        CancellationToken cancellationToken);
    Task<Result<TwoFactorChallengeResponse>> CreateSignInChallengeAsync(
        Guid userId,
        Guid? tenantId,
        CancellationToken cancellationToken);
    Task<Result<TwoFactorSignInResponse>> VerifySignInAsync(
        string twoFactorToken,
        string code,
        CancellationToken cancellationToken);
}
