using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Auth.Contracts;
using Lumora.Core.Application.Features.Auth.Errors;
using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Application.Features.Branding;
using Lumora.Core.Application.Features.Notifications.Interfaces;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Auth.Services;

/// <summary>
/// Account rules for external sign-in (see <c>docs/external-sign-in-plan.md</c>): an identity
/// that is already linked signs in; a matching email is linked only when the provider verified it;
/// otherwise a new account joins the public tenant of the host.
/// </summary>
public sealed class ExternalLoginService(
    IUserProviderRepository links,
    IUserRepository users,
    IUserService userService,
    ITenantAuthenticationService tenantAuthentication,
    INotificationService notifications,
    IUnitOfWork unitOfWork,
    TimeProvider time) : IExternalLoginService
{
    private const int MaxLength = 250;

    public async Task<Result<ExternalSignInResolution>> SignInAsync(
        ExternalLoginInfo login,
        string host,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(login);
        if (!IsValid(login)) return Result<ExternalSignInResolution>.Failure(ExternalLoginErrors.ProviderUnavailable);

        var link = await links.FindByProviderKeyAsync(login.Provider, login.ProviderUserId, cancellationToken);
        if (link is not null)
        {
            Refresh(link, login);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return await ResolveLinkedUserAsync(link.User, cancellationToken);
        }

        var email = login.Email?.Trim();
        if (string.IsNullOrWhiteSpace(email) || email.Length > 150)
            return Result<ExternalSignInResolution>.Failure(ExternalLoginErrors.EmailMissing);

        var user = await users.GetUserAsync(email, cancellationToken);
        return user is null
            ? await CreateAsync(login, email, host, cancellationToken)
            : await LinkByEmailAsync(user, login, cancellationToken);
    }

    public async Task<Result<LinkedLoginsResponse>> LinkAsync(
        Guid userId,
        ExternalLoginInfo login,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(login);
        if (!IsValid(login)) return Result<LinkedLoginsResponse>.Failure(ExternalLoginErrors.ProviderUnavailable);

        var existing = await links.FindByProviderKeyAsync(login.Provider, login.ProviderUserId, cancellationToken);
        if (existing is not null && existing.UserId != userId)
            return Result<LinkedLoginsResponse>.Failure(ExternalLoginErrors.LinkedElsewhere);

        if (existing is null)
        {
            var userLinks = await links.ListByUserAsync(userId, cancellationToken);
            if (userLinks.Any(link => link.Provider == login.Provider))
                return Result<LinkedLoginsResponse>.Failure(ExternalLoginErrors.ProviderAlreadyLinked);
            await links.AddAsync(NewLink(userId, login), cancellationToken);
        }
        else
        {
            Refresh(existing, login);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await ListAsync(userId, cancellationToken);
    }

    public async Task<Result<LinkedLoginsResponse>> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(userId, cancellationToken);
        if (user is null) return Result<LinkedLoginsResponse>.Failure(UserErrors.NotFound);
        var userLinks = await links.ListByUserAsync(userId, cancellationToken);
        return Result<LinkedLoginsResponse>.Success(new LinkedLoginsResponse(
            !string.IsNullOrEmpty(user.PasswordHash),
            userLinks.Select(link => new LinkedLoginResponse(link.Provider, link.ProviderEmail, link.CreatedAt)).ToList()));
    }

    public async Task<Result<LinkedLoginsResponse>> UnlinkAsync(
        Guid userId,
        string provider,
        CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(userId, cancellationToken);
        if (user is null) return Result<LinkedLoginsResponse>.Failure(UserErrors.NotFound);
        var userLinks = await links.ListByUserAsync(userId, cancellationToken);
        var target = userLinks.FirstOrDefault(link => link.Provider == provider);
        if (target is null) return Result<LinkedLoginsResponse>.Failure(ExternalLoginErrors.NotLinked);
        if (string.IsNullOrEmpty(user.PasswordHash) && userLinks.Count == 1)
            return Result<LinkedLoginsResponse>.Failure(ExternalLoginErrors.LastSignInMethod);

        links.Delete(target);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await ListAsync(userId, cancellationToken);
    }

    private async Task<Result<ExternalSignInResolution>> ResolveLinkedUserAsync(
        UserEntity user,
        CancellationToken cancellationToken)
    {
        if (!user.IsVerified)
        {
            // Created from a provider that does not verify emails: the email code is still pending.
            // A cooldown failure only means a code was sent moments ago.
            await userService.SendVerificationCodeAsync(user.Email, cancellationToken);
            return Result<ExternalSignInResolution>.Success(ExternalSignInResolution.VerifyEmail(user.Email));
        }

        return user.IsActive
            ? Result<ExternalSignInResolution>.Success(ExternalSignInResolution.SignedIn(ToResponse(user)))
            : Result<ExternalSignInResolution>.Failure(AuthErrors.AccountInactive);
    }

    private async Task<Result<ExternalSignInResolution>> LinkByEmailAsync(
        UserEntity user,
        ExternalLoginInfo login,
        CancellationToken cancellationToken)
    {
        // Facebook and Microsoft do not guarantee the email belongs to the person: linking on it
        // would let anyone who registers that address there take over the Lumora account.
        if (!login.EmailVerified) return Result<ExternalSignInResolution>.Failure(ExternalLoginErrors.EmailNotVerified);
        if (user.IsVerified && !user.IsActive) return Result<ExternalSignInResolution>.Failure(AuthErrors.AccountInactive);

        var userLinks = await links.ListByUserAsync(user.Id, cancellationToken);
        if (userLinks.Any(link => link.Provider == login.Provider))
            return Result<ExternalSignInResolution>.Failure(ExternalLoginErrors.ProviderAlreadyLinked);

        var wasVerified = user.IsVerified;
        if (!wasVerified)
        {
            // Someone registered this email without proving it. The provider just proved it, so the
            // account is theirs now and the unproven password must not keep working.
            user.IsVerified = true;
            user.IsActive = true;
            user.PasswordHash = null;
            user.UpdatedAt = time.GetUtcNow().UtcDateTime;
            users.Update(user);
        }

        await links.AddAsync(NewLink(user.Id, login), cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!wasVerified)
        {
            var activation = await tenantAuthentication.ActivateInvitedMembershipsAsync(user.Id, cancellationToken);
            if (!activation.IsSuccess) return Result<ExternalSignInResolution>.Failure(activation.Error!);
        }

        return Result<ExternalSignInResolution>.Success(ExternalSignInResolution.SignedIn(ToResponse(user)));
    }

    private async Task<Result<ExternalSignInResolution>> CreateAsync(
        ExternalLoginInfo login,
        string email,
        string host,
        CancellationToken cancellationToken)
    {
        var tenantId = await tenantAuthentication.GetPublicTenantIdForSignupAsync(host, cancellationToken);
        if (!tenantId.IsSuccess) return Result<ExternalSignInResolution>.Failure(tenantId.Error!);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var (firstName, lastName) = Names(login);
        var created = await userService.AddAsync(new UserRequest(email, firstName, lastName, null), cancellationToken);
        if (!created.IsSuccess) return Result<ExternalSignInResolution>.Failure(created.Error!);

        var user = await users.GetByIdAsync(created.Value!.Id, cancellationToken)
            ?? throw new InvalidOperationException("The created user could not be loaded.");
        user.IsVerified = login.EmailVerified;
        user.IsActive = login.EmailVerified;
        users.Update(user);
        await links.AddAsync(NewLink(user.Id, login), cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        var membership = await tenantAuthentication.PreparePublicSignupAsync(tenantId.Value, user.Id, cancellationToken);
        if (!membership.IsSuccess) return Result<ExternalSignInResolution>.Failure(membership.Error!);
        var welcome = await notifications.CreateWelcomeAsync(user.Id, tenantId.Value, cancellationToken);
        if (!welcome.IsSuccess) return Result<ExternalSignInResolution>.Failure(welcome.Error!);

        if (!login.EmailVerified)
        {
            var code = await userService.SendVerificationCodeAsync(user.Email, cancellationToken);
            if (!code.IsSuccess) return Result<ExternalSignInResolution>.Failure(code.Error!);
        }

        await transaction.CommitAsync(cancellationToken);
        return Result<ExternalSignInResolution>.Success(login.EmailVerified
            ? ExternalSignInResolution.SignedIn(ToResponse(user))
            : ExternalSignInResolution.VerifyEmail(user.Email));
    }

    private UserProviderEntity NewLink(Guid userId, ExternalLoginInfo login)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return new UserProviderEntity
        {
            UserId = userId,
            Provider = login.Provider,
            ProviderUserId = login.ProviderUserId,
            ProviderEmail = Clip(login.Email?.Trim()),
            ProviderDisplayName = Clip(login.DisplayName?.Trim()),
            IsEmailVerified = login.EmailVerified,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    private void Refresh(UserProviderEntity link, ExternalLoginInfo login)
    {
        // A provider may stop sharing the email later; keep what was stored when it is absent.
        if (!string.IsNullOrWhiteSpace(login.Email)) link.ProviderEmail = Clip(login.Email.Trim());
        if (!string.IsNullOrWhiteSpace(login.DisplayName)) link.ProviderDisplayName = Clip(login.DisplayName.Trim());
        link.IsEmailVerified = login.EmailVerified || link.IsEmailVerified;
        link.UpdatedAt = time.GetUtcNow().UtcDateTime;
    }

    private static (string? FirstName, string? LastName) Names(ExternalLoginInfo login)
    {
        if (!string.IsNullOrWhiteSpace(login.FirstName) || !string.IsNullOrWhiteSpace(login.LastName))
            return (Clip(login.FirstName?.Trim()), Clip(login.LastName?.Trim()));
        var parts = login.DisplayName?.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries) ?? [];
        return (Clip(parts.ElementAtOrDefault(0)), Clip(parts.ElementAtOrDefault(1)));
    }

    private static bool IsValid(ExternalLoginInfo login) =>
        ExternalLoginProviders.IsKnown(login.Provider) &&
        !string.IsNullOrWhiteSpace(login.ProviderUserId) &&
        login.ProviderUserId.Length <= MaxLength;

    private static string? Clip(string? value) =>
        string.IsNullOrEmpty(value) ? null : value.Length <= MaxLength ? value : value[..MaxLength];

    private static UserResponse ToResponse(UserEntity user) => new(
        user.Email, user.FirstName, user.LastName, user.Id,
        BrandingImages.UserAvatarUrl(user.Id, user.AvatarBlobName));
}
