using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Notifications.Interfaces;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Tenants.Services;

public sealed class PublicTenantSignupService(
    IUserService userService,
    ITenantAuthenticationService tenantAuthenticationService,
    INotificationService notificationService,
    IUnitOfWork unitOfWork) : IPublicTenantSignupService
{
    public async Task<Result<UserResponse>> SignupAsync(
        Guid tenantId,
        UserRequest request,
        CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        var user = await userService.AddAsync(request, cancellationToken);
        if (!user.IsSuccess)
        {
            return Result<UserResponse>.Failure(user.Error!);
        }
        var createdUser = user.Value
            ?? throw new InvalidOperationException("User creation returned success without a user.");

        var membership = await tenantAuthenticationService.PreparePublicSignupAsync(
            tenantId,
            createdUser.Id,
            cancellationToken);
        if (!membership.IsSuccess)
        {
            return Result<UserResponse>.Failure(membership.Error!);
        }

        var welcome = await notificationService.CreateWelcomeAsync(
            createdUser.Id,
            tenantId,
            cancellationToken);
        if (!welcome.IsSuccess)
        {
            return Result<UserResponse>.Failure(welcome.Error!);
        }

        var verification = await userService.SendVerificationCodeAsync(
            createdUser.Email,
            cancellationToken);
        if (!verification.IsSuccess)
        {
            return Result<UserResponse>.Failure(verification.Error!);
        }

        await transaction.CommitAsync(cancellationToken);
        return user;
    }
}
