using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Lumora.Core.Api.Controllers;

// "Forgot password": a 6-digit code by email (the password-reset template, same pipeline as email verification),
// then a new password with that code.
public partial class AuthController
{
    [HttpPost("password-reset/request")]
    [AllowAnonymous]
    [EnableRateLimiting("twoFactor")]
    [EndpointSummary("Email a password-reset code; the answer is the same whether or not the account exists")]
    public async Task<ActionResult<EmailVerificationResponse>> RequestPasswordReset(
        [FromBody] RequestPasswordResetRequest request,
        [FromServices] IPasswordResetService passwordReset,
        CancellationToken cancellationToken)
    {
        var result = await passwordReset.RequestAsync(request.Email, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<EmailVerificationResponse>(result.Error!);
    }

    [HttpPost("password-reset/confirm")]
    [AllowAnonymous]
    [EnableRateLimiting("twoFactor")]
    [EndpointSummary("Set a new password with the emailed code; signs the account out on every device")]
    public async Task<IActionResult> ResetPassword(
        [FromBody] ResetPasswordRequest request,
        [FromServices] IPasswordResetService passwordReset,
        CancellationToken cancellationToken)
    {
        var result = await passwordReset.ResetAsync(request, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }
}
