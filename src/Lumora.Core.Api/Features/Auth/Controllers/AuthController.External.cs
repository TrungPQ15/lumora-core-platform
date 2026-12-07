using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Api.Features.Auth.ExternalSignIn;
using Lumora.Core.Api.Features.Shared.Attributes;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Auth;
using Lumora.Core.Application.Features.Auth.Contracts;
using Lumora.Core.Application.Features.Auth.Errors;
using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Api.Controllers;

/// <summary>
/// Sign-in and account linking with Google, Facebook and Microsoft. The flow and the
/// account rules are described in <c>docs/external-sign-in-plan.md</c>.
/// </summary>
public partial class AuthController
{
    [HttpGet("external/providers")]
    [AllowAnonymous]
    public ActionResult<ExternalProvidersResponse> ExternalProviders(
      [FromServices] IOptions<ExternalAuthOptions> options) =>
        Ok(new ExternalProvidersResponse(options.Value.EnabledProviders()));

    /// <summary>Opened by the browser (a full-page navigation, not fetch); redirects to the provider.</summary>
    [HttpGet("external/{provider}/start")]
    [AllowAnonymous]
    [EnableRateLimiting(ExternalAuthenticationExtensions.RateLimitPolicy)]
    public IActionResult StartExternalSignIn(
      string provider,
      [FromQuery] string? mode,
      [FromQuery] string? returnUrl,
      [FromQuery] string? codeChallenge,
      [FromServices] IOptions<ExternalAuthOptions> options,
      [FromServices] ExternalReturnUrlValidator returnUrls)
    {
        if (!options.Value.EnabledProviders().Contains(provider, StringComparer.Ordinal))
            return this.ToErrorResult(ExternalLoginErrors.ProviderUnavailable);
        if (!returnUrls.IsAllowed(returnUrl) ||
            !ExternalSignInModes.IsKnown(mode) ||
            !ExternalSignInTicketProtector.IsValidChallenge(codeChallenge))
            return BadRequest();

        Guid? linkUserId = null;
        if (mode == ExternalSignInModes.Link)
        {
            if (!_currentUser.UserId.HasValue) return Redirect($"{returnUrl}#externalError=unauthorized");
            linkUserId = _currentUser.UserId.Value;
        }

        var properties = new AuthenticationProperties
        {
            RedirectUri = $"/{ApiRoutes.Auth}/external/{provider}/complete"
        };
        properties.Items[ExternalAuthenticationExtensions.ReturnUrlItem] = returnUrl;
        properties.Items[ExternalAuthenticationExtensions.ModeItem] = mode;
        properties.Items[ExternalAuthenticationExtensions.ChallengeItem] = codeChallenge;
        if (linkUserId.HasValue)
            properties.Items[ExternalAuthenticationExtensions.LinkUserItem] = linkUserId.Value.ToString();
        return Challenge(properties, ExternalAuthenticationExtensions.SchemeFor(provider));
    }

    /// <summary>The provider handler lands here after its callback; hands a sealed ticket back to the client.</summary>
    [HttpGet("external/{provider}/complete")]
    [AllowAnonymous]
    public async Task<IActionResult> CompleteExternalSignIn(
      string provider,
      [FromServices] ExternalSignInTicketProtector tickets,
      [FromServices] ExternalReturnUrlValidator returnUrls)
    {
        var result = await HttpContext.AuthenticateAsync(ExternalAuthenticationExtensions.ExternalScheme);
        await HttpContext.SignOutAsync(ExternalAuthenticationExtensions.ExternalScheme);
        var items = result.Properties?.Items;
        string? Item(string key) => items is not null && items.TryGetValue(key, out var value) ? value : null;

        var returnUrl = Item(ExternalAuthenticationExtensions.ReturnUrlItem);
        if (!result.Succeeded || !returnUrls.IsAllowed(returnUrl)) return BadRequest();

        var mode = Item(ExternalAuthenticationExtensions.ModeItem);
        var challenge = Item(ExternalAuthenticationExtensions.ChallengeItem);
        var login = ExternalLoginProviders.IsKnown(provider)
            ? ExternalLoginClaims.Read(provider, result.Principal!)
            : null;
        if (login is null || !ExternalSignInModes.IsKnown(mode) || !ExternalSignInTicketProtector.IsValidChallenge(challenge))
            return Redirect($"{returnUrl}#externalError=failed");

        Guid? linkUserId = Guid.TryParse(Item(ExternalAuthenticationExtensions.LinkUserItem), out var parsed) ? parsed : null;
        var ticket = tickets.Protect(new ExternalSignInTicket(
            Guid.NewGuid().ToString("N"), mode!, linkUserId, challenge!, login));
        return Redirect($"{returnUrl}#ticket={Uri.EscapeDataString(ticket)}");
    }

    /// <summary>Answers like <c>auth/signin</c>, or asks for the email code when the provider did not verify the email.</summary>
    [HttpPost("external/exchange")]
    [AllowAnonymous]
    [EnableRateLimiting(ExternalAuthenticationExtensions.RateLimitPolicy)]
    public async Task<ActionResult<ProfileResponse>> ExchangeExternalTicket(
      [FromBody] ExternalTicketRequest request,
      [FromServices] ExternalSignInTicketProtector tickets,
      [FromServices] IExternalLoginService externalLogins,
      [FromServices] IUserInvitationService invitations,
      CancellationToken cancellationToken)
    {
        var ticket = tickets.Open(request.Ticket, request.CodeVerifier, ExternalSignInModes.SignIn);
        if (ticket is null) return this.ToErrorResult<ProfileResponse>(ExternalLoginErrors.TicketInvalid);

        var resolution = await externalLogins.SignInAsync(ticket.Login, GetAuthenticationHost(), cancellationToken);
        if (!resolution.IsSuccess) return this.ToErrorResult<ProfileResponse>(resolution.Error!);
        if (resolution.Value!.User is null)
        {
            ClearAuthCookies();
            return Ok(new ExternalEmailVerificationResponse(true, resolution.Value.EmailToVerify!));
        }

        return await ContinueSignInAsync(resolution.Value.User, request.InvitationToken, invitations, cancellationToken);
    }

    [HttpGet("external/logins")]
    [Authorize(Policy = Permissions.Settings.View)]
    [TenantScopeOptional]
    public async Task<ActionResult<LinkedLoginsResponse>> ExternalLogins(
      [FromServices] IExternalLoginService externalLogins,
      CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue) return this.UnauthorizedError();
        var response = await externalLogins.ListAsync(_currentUser.UserId.Value, cancellationToken);
        return response.IsSuccess ? Ok(response.Value) : this.ToErrorResult<LinkedLoginsResponse>(response.Error!);
    }

    /// <summary>Links the identity in a <c>mode=link</c> ticket that this same user started.</summary>
    [HttpPost("external/link")]
    [Authorize(Policy = Permissions.Settings.Update)]
    [TenantScopeOptional]
    [EnableRateLimiting(ExternalAuthenticationExtensions.RateLimitPolicy)]
    public async Task<ActionResult<LinkedLoginsResponse>> LinkExternalLogin(
      [FromBody] ExternalTicketRequest request,
      [FromServices] ExternalSignInTicketProtector tickets,
      [FromServices] IExternalLoginService externalLogins,
      CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue) return this.UnauthorizedError();
        var ticket = tickets.Open(request.Ticket, request.CodeVerifier, ExternalSignInModes.Link);
        if (ticket is null || ticket.LinkUserId != _currentUser.UserId.Value)
            return this.ToErrorResult<LinkedLoginsResponse>(ExternalLoginErrors.TicketInvalid);

        var response = await externalLogins.LinkAsync(_currentUser.UserId.Value, ticket.Login, cancellationToken);
        return response.IsSuccess ? Ok(response.Value) : this.ToErrorResult<LinkedLoginsResponse>(response.Error!);
    }

    [HttpDelete("external/logins/{provider}")]
    [Authorize(Policy = Permissions.Settings.Update)]
    [TenantScopeOptional]
    public async Task<ActionResult<LinkedLoginsResponse>> UnlinkExternalLogin(
      string provider,
      [FromServices] IExternalLoginService externalLogins,
      CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue) return this.UnauthorizedError();
        if (!ExternalLoginProviders.IsKnown(provider))
            return this.ToErrorResult<LinkedLoginsResponse>(ExternalLoginErrors.NotLinked);
        var response = await externalLogins.UnlinkAsync(_currentUser.UserId.Value, provider, cancellationToken);
        return response.IsSuccess ? Ok(response.Value) : this.ToErrorResult<LinkedLoginsResponse>(response.Error!);
    }
}
