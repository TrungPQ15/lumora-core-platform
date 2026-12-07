using Lumora.Core.Application.Features.Branding;
using System.Security.Cryptography;
using System.Text;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Configurations;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Application.Services;

public class UserService : IUserService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserRepository _userRepository;
    private readonly IPasswordService _passwordService;
    private readonly IEmailVerificationRepository _emailVerificationRepository;
    private readonly IEmailVerificationMessagePublisher _emailMessagePublisher;
    private readonly EmailVerificationOptions _emailVerificationOptions;
    private readonly ISignInThrottle? _signInThrottle;

    // Checked against when the email has no password, so an unknown address costs the same time as a wrong password
    // and the answer's timing does not tell which emails have accounts.
    private static readonly Lazy<string> DecoyPasswordHash = new(() =>
        new Microsoft.AspNetCore.Identity.PasswordHasher<UserEntity>().HashPassword(new UserEntity(),
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))));

    public UserService(
        IUserRepository userRepository,
        IUnitOfWork unitOfWork,
        IPasswordService passwordService,
        IEmailVerificationRepository emailVerificationRepository,
        IEmailVerificationMessagePublisher emailMessagePublisher,
        IOptions<EmailVerificationOptions> emailVerificationOptions,
        ISignInThrottle? signInThrottle = null)
    {
        _signInThrottle = signInThrottle;
        _unitOfWork = unitOfWork;
        _userRepository = userRepository;
        _passwordService = passwordService;
        _emailVerificationRepository = emailVerificationRepository;
        _emailMessagePublisher = emailMessagePublisher;
        _emailVerificationOptions = emailVerificationOptions.Value;
    }

    public async Task<Result<UserResponse>> AddAsync(UserRequest entity, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var normalizedEmail = entity.Email?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedEmail))
        {
            return Result<UserResponse>.Failure(AuthErrors.FieldsIsRequired);
        }

        if (await _userRepository.GetUserAsync(normalizedEmail, cancellationToken) is not null)
        {
            return Result<UserResponse>.Failure(AuthErrors.EmailAlreadyExists);
        }

        UserEntity userEntity = new UserEntity
        {
            Email = normalizedEmail,
            FirstName = entity.FirstName?.Trim(),
            LastName = entity.LastName?.Trim(),
        };

        string? passwordHash = null;

        if (!string.IsNullOrWhiteSpace(entity.Password))
        {
            passwordHash = _passwordService.HashPassword(userEntity, entity.Password.Trim());
        }

        userEntity.PasswordHash = passwordHash;

        // Roles come with tenant memberships (roles per tenant, 2026-11-26): joining a tenant gives Member there.
        await _userRepository.AddAsync(userEntity, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<UserResponse>.Success(new UserResponse(userEntity.Email, userEntity.FirstName, userEntity.LastName, userEntity.Id,
            BrandingImages.UserAvatarUrl(userEntity.Id, userEntity.AvatarBlobName)));
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetByIdAsync(id, cancellationToken);

        if (user is null)
        {
            return Result.Failure(UserErrors.NotFound);
        }

        if (user.IsActive) return Result.Failure(UserErrors.DeactivateBeforeDelete);
        return await _userRepository.TryDeleteUnusedAsync(id, cancellationToken)
            ? Result.Success()
            : Result.Failure(UserErrors.HasRelatedData);
    }

    public async Task<Result<UserResponse>> UpdateProfileAsync(
        Guid userId,
        UpdateProfileRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return Result<UserResponse>.Failure(UserErrors.NotFound);
        }

        user.FirstName = request.FirstName?.Trim();
        user.LastName = request.LastName?.Trim();
        user.UpdatedAt = DateTime.UtcNow;
        _userRepository.Update(user);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<UserResponse>.Success(new UserResponse(
            user.Email,
            user.FirstName,
            user.LastName,
            user.Id,
            BrandingImages.UserAvatarUrl(user.Id, user.AvatarBlobName)));
    }

    public async Task<Result> ChangePasswordAsync(
        Guid userId,
        ChangePasswordRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.CurrentPassword) ||
            string.IsNullOrWhiteSpace(request.NewPassword))
        {
            return Result.Failure(UserErrors.PasswordRequired);
        }

        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return Result.Failure(UserErrors.NotFound);
        }

        if (string.IsNullOrWhiteSpace(user.PasswordHash) ||
            !_passwordService.VerifyPassword(user, user.PasswordHash, request.CurrentPassword))
        {
            return Result.Failure(UserErrors.CurrentPasswordInvalid);
        }

        user.PasswordHash = _passwordService.HashPassword(user, request.NewPassword);
        user.UpdatedAt = DateTime.UtcNow;
        _userRepository.Update(user);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<EmailVerificationResponse>> SendVerificationCodeAsync(
        string email,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = email?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedEmail))
        {
            return Result<EmailVerificationResponse>.Failure(AuthErrors.FieldsIsRequired);
        }

        var user = await _userRepository.GetUserAsync(normalizedEmail, cancellationToken);
        var now = DateTime.UtcNow;
        if (user is null)
        {
            return Result<EmailVerificationResponse>.Success(
                new EmailVerificationResponse(
                    normalizedEmail,
                    now.AddMinutes(_emailVerificationOptions.CodeLifetimeMinutes),
                    _emailVerificationOptions.ResendCooldownSeconds));
        }

        if (user.IsVerified)
        {
            return Result<EmailVerificationResponse>.Success(
                new EmailVerificationResponse(
                    user.Email,
                    now.AddMinutes(_emailVerificationOptions.CodeLifetimeMinutes),
                    _emailVerificationOptions.ResendCooldownSeconds));
        }

        var pending = await _emailVerificationRepository.GetLatestPendingAsync(
            user.Id,
            cancellationToken);
        if (pending is not null && pending.AvailableAt > now)
        {
            return Result<EmailVerificationResponse>.Failure(AuthErrors.VerificationCodeCooldown);
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000)
            .ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        var expiresAt = now.AddMinutes(_emailVerificationOptions.CodeLifetimeMinutes);
        if (pending is not null)
        {
            pending.IsUsed = true;
            _emailVerificationRepository.Update(pending);
        }

        await _emailVerificationRepository.AddAsync(
            new EmailVerificationCodeEntity
            {
                UserId = user.Id,
                CodeHash = HashVerificationCode(code),
                ExpiresAt = expiresAt,
                AvailableAt = now.AddSeconds(_emailVerificationOptions.ResendCooldownSeconds)
            },
            cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        await _emailMessagePublisher.PublishAsync(
            user.Email,
            code,
            expiresAt,
            cancellationToken);

        return Result<EmailVerificationResponse>.Success(
            new EmailVerificationResponse(
                user.Email,
                expiresAt,
                _emailVerificationOptions.ResendCooldownSeconds));
    }

    public async Task<Result<UserResponse>> ConfirmEmailAsync(
        ConfirmEmailRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalizedEmail = request.Email?.Trim();
        var normalizedCode = request.Code?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedEmail) || string.IsNullOrWhiteSpace(normalizedCode))
        {
            return Result<UserResponse>.Failure(AuthErrors.VerificationCodeInvalid);
        }

        var user = await _userRepository.GetUserAsync(normalizedEmail, cancellationToken);
        if (user is null)
        {
            return Result<UserResponse>.Failure(AuthErrors.VerificationCodeInvalid);
        }

        if (user.IsVerified)
        {
            return Result<UserResponse>.Failure(AuthErrors.VerificationCodeInvalid);
        }

        var verification = await _emailVerificationRepository.GetLatestActiveAsync(
            user.Id,
            cancellationToken);
        if (verification is null ||
            verification.FailedAttempts >= _emailVerificationOptions.MaxFailedAttempts)
        {
            return Result<UserResponse>.Failure(AuthErrors.VerificationCodeInvalid);
        }

        var suppliedHash = HashVerificationCode(normalizedCode);
        if (!CryptographicOperations.FixedTimeEquals(
            Convert.FromHexString(verification.CodeHash),
            Convert.FromHexString(suppliedHash)))
        {
            verification.FailedAttempts++;
            if (verification.FailedAttempts >= _emailVerificationOptions.MaxFailedAttempts)
            {
                verification.IsUsed = true;
            }

            _emailVerificationRepository.Update(verification);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            return Result<UserResponse>.Failure(AuthErrors.VerificationCodeInvalid);
        }

        verification.IsUsed = true;
        verification.UsedAt = DateTime.UtcNow;
        user.IsVerified = true;
        user.IsActive = true;
        user.UpdatedAt = DateTime.UtcNow;
        _emailVerificationRepository.Update(verification);
        _userRepository.Update(user);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<UserResponse>.Success(new UserResponse(
            user.Email,
            user.FirstName,
            user.LastName,
            user.Id,
            BrandingImages.UserAvatarUrl(user.Id, user.AvatarBlobName)));
    }

    private static string HashVerificationCode(string code)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
    }

    public async Task<Result<UserResponse>> VerifyAccountAsync(UserLoginRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalizedEmail = request.Email?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedEmail) || string.IsNullOrWhiteSpace(request.Password))
        {
            return Result<UserResponse>.Failure(Errors.AuthErrors.FieldsIsRequired);
        }

        if (_signInThrottle?.LockedUntil(normalizedEmail) is not null)
        {
            return Result<UserResponse>.Failure(AuthErrors.TooManySignInAttempts);
        }

        var user = await _userRepository.GetUserAsync(normalizedEmail, cancellationToken);

        if (user == null || String.IsNullOrWhiteSpace(user.PasswordHash))
        {
            _passwordService.VerifyPassword(user ?? new UserEntity(), DecoyPasswordHash.Value, request.Password);
            _signInThrottle?.Failed(normalizedEmail);
            return Result<UserResponse>.Failure(Errors.AuthErrors.UserNameOrPasswordIsWrong);
        }

        var verifyPassword = _passwordService.VerifyPassword(user, user.PasswordHash, request.Password);

        if (!verifyPassword)
        {
            _signInThrottle?.Failed(normalizedEmail);
            return Result<UserResponse>.Failure(Errors.AuthErrors.UserNameOrPasswordIsWrong);
        }

        _signInThrottle?.Succeeded(normalizedEmail);

        if (!user.IsVerified)
        {
            return Result<UserResponse>.Failure(AuthErrors.EmailNotVerified);
        }

        if (!user.IsActive)
        {
            return Result<UserResponse>.Failure(AuthErrors.AccountInactive);
        }

        return Result<UserResponse>.Success(new UserResponse(user.Email, user.FirstName, user.LastName, user.Id,
            BrandingImages.UserAvatarUrl(user.Id, user.AvatarBlobName)));
    }
}