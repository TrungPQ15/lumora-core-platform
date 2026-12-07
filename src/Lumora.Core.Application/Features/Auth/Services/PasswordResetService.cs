using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Configurations;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Application.Services;

public sealed record RequestPasswordResetRequest(string Email);

public sealed record ResetPasswordRequest(string Email, string Code, string NewPassword);

public sealed class RequestPasswordResetRequestValidator : AbstractValidator<RequestPasswordResetRequest>
{
    public RequestPasswordResetRequestValidator() =>
        RuleFor(request => request.Email).NotEmpty().EmailAddress().MaximumLength(320);
}

public sealed class ResetPasswordRequestValidator : AbstractValidator<ResetPasswordRequest>
{
    public const int MinPasswordLength = 8;

    public ResetPasswordRequestValidator()
    {
        RuleFor(request => request.Email).NotEmpty().EmailAddress().MaximumLength(320);
        RuleFor(request => request.Code).NotEmpty().Matches("^[0-9]{6}$");
        RuleFor(request => request.NewPassword).NotEmpty().MinimumLength(MinPasswordLength).MaximumLength(256);
    }
}

public interface IPasswordResetService
{
    /// <summary>
    /// Emails a 6-digit code (the password-reset template) to an account with this email. The answer is the same
    /// whether or not the account exists, so the form cannot be used to find accounts.
    /// </summary>
    Task<Result<EmailVerificationResponse>> RequestAsync(string email, CancellationToken cancellationToken);

    /// <summary>
    /// Sets a new password with a valid code, confirms the email (the code proves the person reads it) and signs the
    /// account out everywhere.
    /// </summary>
    Task<Result> ResetAsync(ResetPasswordRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Password reset on the email-verification pipeline: the same code table (with its purpose), lifetime, cooldown and
/// attempt limit, and the same queue; the email uses the password-reset template.
/// </summary>
public sealed class PasswordResetService(
    IUserRepository users,
    IEmailVerificationRepository codes,
    IEmailVerificationMessagePublisher publisher,
    IPasswordService passwords,
    IDeviceSessionRepository sessions,
    IUnitOfWork unitOfWork,
    IOptions<EmailVerificationOptions> options) : IPasswordResetService
{
    private readonly EmailVerificationOptions _options = options.Value;

    public async Task<Result<EmailVerificationResponse>> RequestAsync(string email, CancellationToken cancellationToken)
    {
        var normalized = email?.Trim();
        if (string.IsNullOrWhiteSpace(normalized)) return Result<EmailVerificationResponse>.Failure(AuthErrors.FieldsIsRequired);
        var now = DateTime.UtcNow;
        var response = new EmailVerificationResponse(normalized, now.AddMinutes(_options.CodeLifetimeMinutes), _options.ResendCooldownSeconds);

        var user = await users.GetUserAsync(normalized, cancellationToken);
        // Unknown or switched-off accounts get the same answer and no email.
        if (user is null || !user.IsActive && user.IsVerified) return Result<EmailVerificationResponse>.Success(response);

        var pending = await codes.GetLatestPendingAsync(user.Id, cancellationToken, EmailCodePurpose.PasswordReset);
        if (pending is not null && pending.AvailableAt > now)
            return Result<EmailVerificationResponse>.Failure(AuthErrors.VerificationCodeCooldown);
        if (pending is not null)
        {
            pending.IsUsed = true;
            codes.Update(pending);
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        var expiresAt = now.AddMinutes(_options.CodeLifetimeMinutes);
        await codes.AddAsync(new EmailVerificationCodeEntity
        {
            UserId = user.Id,
            Purpose = EmailCodePurpose.PasswordReset,
            CodeHash = Hash(code),
            ExpiresAt = expiresAt,
            AvailableAt = now.AddSeconds(_options.ResendCooldownSeconds)
        }, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await publisher.PublishAsync(user.Email, code, expiresAt, cancellationToken, EmailTemplateCatalog.PasswordReset);
        return Result<EmailVerificationResponse>.Success(response with { Email = user.Email, ExpiresAt = expiresAt });
    }

    public async Task<Result> ResetAsync(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var email = request.Email?.Trim();
        var code = request.Code?.Trim();
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(code)) return Result.Failure(AuthErrors.VerificationCodeInvalid);
        if (string.IsNullOrEmpty(request.NewPassword) || request.NewPassword.Length < ResetPasswordRequestValidator.MinPasswordLength)
            return Result.Failure(UserErrors.PasswordRequired);

        var user = await users.GetUserAsync(email, cancellationToken);
        if (user is null) return Result.Failure(AuthErrors.VerificationCodeInvalid);
        var saved = await codes.GetLatestActiveAsync(user.Id, cancellationToken, EmailCodePurpose.PasswordReset);
        if (saved is null || saved.FailedAttempts >= _options.MaxFailedAttempts) return Result.Failure(AuthErrors.VerificationCodeInvalid);

        if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(saved.CodeHash), Convert.FromHexString(Hash(code))))
        {
            saved.FailedAttempts++;
            if (saved.FailedAttempts >= _options.MaxFailedAttempts) saved.IsUsed = true;
            codes.Update(saved);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Failure(AuthErrors.VerificationCodeInvalid);
        }

        var now = DateTime.UtcNow;
        saved.IsUsed = true;
        saved.UsedAt = now;
        user.PasswordHash = passwords.HashPassword(user, request.NewPassword);
        // The code shows the person reads this mailbox, which is what email verification checks.
        user.IsVerified = true;
        user.UpdatedAt = now;
        codes.Update(saved);
        users.Update(user);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        // Whoever knew the old password is signed out on every device.
        await sessions.RevokeAsync(user.Id, null, null, now, cancellationToken);
        return Result.Success();
    }

    private static string Hash(string code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
}
