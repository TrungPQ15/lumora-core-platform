
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Services;

public interface IUserService
{
    Task<Result<UserResponse>> AddAsync(UserRequest entity, CancellationToken cancellationToken);
    Task<Result<UserResponse>> VerifyAccountAsync(UserLoginRequest request, CancellationToken cancellationToken);
    Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken);
    Task<Result<UserResponse>> UpdateProfileAsync(
        Guid userId,
        UpdateProfileRequest request,
        CancellationToken cancellationToken);
    Task<Result> ChangePasswordAsync(
        Guid userId,
        ChangePasswordRequest request,
        CancellationToken cancellationToken);
    Task<Result<EmailVerificationResponse>> SendVerificationCodeAsync(
        string email,
        CancellationToken cancellationToken);
    Task<Result<UserResponse>> ConfirmEmailAsync(
        ConfirmEmailRequest request,
        CancellationToken cancellationToken);
}