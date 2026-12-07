using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Api.Features.Auth.Contracts;
using Lumora.Core.Api.Features.Shared.Attributes;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Services;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Application.Configurations;
using Lumora.Core.Application.Features.Tenants.Contracts;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Application.Common.Constants;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Api.Controllers;

[ApiController]
[Route(ApiRoutes.Auth)]
public partial class AuthController : ControllerBase
{
    private readonly IUserService _userService;
    private readonly IRefreshTokenService _refreshTokenService;
    private readonly IJwtTokenService _jwtTokenService;
    private readonly IUserAccessService _userAccessService;
    private readonly ITenantMembershipService _tenantMembershipService;
    private readonly ITenantAuthenticationService _tenantAuthenticationService;
    private readonly IPublicTenantSignupService _publicTenantSignupService;
    private readonly IWebHostEnvironment _environment;
    private readonly JwtOptions _jwtOptions;
    private readonly IUserQueryService _userQueryService;
    private readonly ICurrentUser _currentUser;
    private readonly ITwoFactorService _twoFactorService;
    private readonly IDeviceSessionService _deviceSessions;

    public AuthController(
      IUserService userService,
      IRefreshTokenService refreshTokenService,
      IJwtTokenService jwtTokenService,
      IUserAccessService userAccessService,
      IUserQueryService userQueryService,
      ICurrentUser currentUser,
      ITenantMembershipService tenantMembershipService,
      ITenantAuthenticationService tenantAuthenticationService,
      IPublicTenantSignupService publicTenantSignupService,
      ITwoFactorService twoFactorService,
      IDeviceSessionService deviceSessions,
      IWebHostEnvironment environment,
      IOptions<JwtOptions> jwtOptions)
    {
        _userService = userService;
        _jwtTokenService = jwtTokenService;
        _userAccessService = userAccessService;
        _refreshTokenService = refreshTokenService;
        _userQueryService = userQueryService;
        _currentUser = currentUser;
        _tenantMembershipService = tenantMembershipService;
        _tenantAuthenticationService = tenantAuthenticationService;
        _publicTenantSignupService = publicTenantSignupService;
        _twoFactorService = twoFactorService;
        _deviceSessions = deviceSessions;
        _environment = environment;
        _jwtOptions = jwtOptions.Value;
    }

    [HttpPost("signup")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Authentication)]
    public async Task<ActionResult<UserResponse>> Signup(
      [FromBody] UserRequest request,
      [FromServices] Lumora.Core.Application.Features.Legal.ILegalDocumentService legal,
      CancellationToken cancellationToken)
    {
        var tenantId = await _tenantAuthenticationService.GetPublicTenantIdForSignupAsync(
          GetAuthenticationHost(),
          cancellationToken);
        if (!tenantId.IsSuccess)
        {
            return this.ToErrorResult<UserResponse>(tenantId.Error!);
        }

        var response = await _publicTenantSignupService.SignupAsync(
          tenantId.Value,
          request,
          cancellationToken);

        if (!response.IsSuccess)
        {
            return this.ToErrorResult<UserResponse>(response.Error!);
        }
        var user = response.Value
            ?? throw new InvalidOperationException("Tenant signup returned success without a user.");
        // The documents in force in the tenant the account joins.
        if (request.AcceptLegal) await legal.AcceptAsync(user.Id, tenantId.Value, null, cancellationToken);

        return CreatedAtAction(
          nameof(UsersController.GetById),
          "Users",
          new { id = user.Id },
          user);
    }

    [HttpPost("verification-code")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Authentication)]
    public async Task<ActionResult<EmailVerificationResponse>> RequestVerificationCode(
      [FromBody] RequestEmailVerificationRequest request,
      CancellationToken cancellationToken)
    {
        var response = await _userService.SendVerificationCodeAsync(
          request.Email,
          cancellationToken);
        return response.IsSuccess
          ? Ok(response.Value)
          : this.ToErrorResult<EmailVerificationResponse>(response.Error!);
    }

    [HttpPost("verify-email")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Authentication)]
    public async Task<ActionResult<ProfileResponse>> VerifyEmail(
      [FromBody] ConfirmEmailRequest request,
      CancellationToken cancellationToken)
    {
        var response = await _userService.ConfirmEmailAsync(
          request,
          cancellationToken);
        if (!response.IsSuccess || response.Value is null)
        {
            return this.ToErrorResult<ProfileResponse>(response.Error!);
        }

        var activation = await _tenantAuthenticationService.ActivateInvitedMembershipsAsync(
          response.Value.Id,
          cancellationToken);
        if (!activation.IsSuccess)
        {
            return this.ToErrorResult<ProfileResponse>(activation.Error!);
        }

        var tenantId = await _tenantAuthenticationService.GetTenantIdForAuthenticatedUserAsync(
          GetAuthenticationHost(),
          response.Value.Id,
          AllowsDevelopmentLoopbackFallback(),
          cancellationToken);
        if (!tenantId.IsSuccess)
        {
            return this.ToErrorResult<ProfileResponse>(tenantId.Error!);
        }

        var session = await CreateProfileAsync(response.Value, cancellationToken, tenantId.Value);
        return CompleteSignIn(session);
    }

    [HttpPost("signin")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Authentication)]
    public async Task<ActionResult<ProfileResponse>> Signin(
      [FromBody] UserLoginRequest request,
      [FromServices] IUserInvitationService invitations,
      CancellationToken cancellationToken)
    {
        var response = await _userService.VerifyAccountAsync(request, cancellationToken);
        var user = response.Value;

        if (!response.IsSuccess || user == null)
        {
            return this.ToErrorResult<ProfileResponse>(response.Error!);
        }

        return await ContinueSignInAsync(user, request.InvitationToken, invitations, cancellationToken);
    }

    /// <summary>
    /// After the credentials (password or external provider) are proven: resolves the tenant or
    /// invitation, asks for the second factor when enabled, otherwise starts the device session.
    /// </summary>
    private async Task<ActionResult<ProfileResponse>> ContinueSignInAsync(
      UserResponse user,
      string? invitationToken,
      IUserInvitationService invitations,
      CancellationToken cancellationToken)
    {
        Guid? signInTenantId;
        if (invitationToken is not null)
        {
            var invitation = await invitations.ValidateSignInAsync(invitationToken, user.Id, cancellationToken);
            if (!invitation.IsSuccess) return this.ToErrorResult<ProfileResponse>(invitation.Error!);
            // Authenticate without granting tenant access; explicit acceptance happens after 2FA.
            signInTenantId = null;
        }
        else
        {
            var tenantId = await _tenantAuthenticationService.GetTenantIdForAuthenticatedUserAsync(
                GetAuthenticationHost(), user.Id, AllowsDevelopmentLoopbackFallback(), cancellationToken);
            if (!tenantId.IsSuccess) return this.ToErrorResult<ProfileResponse>(tenantId.Error!);
            signInTenantId = tenantId.Value;
        }

        var twoFactorStatus = await _twoFactorService.GetStatusAsync(
          user.Id,
          cancellationToken);
        if (!twoFactorStatus.IsSuccess || twoFactorStatus.Value is null)
        {
            return this.ToErrorResult<ProfileResponse>(twoFactorStatus.Error!);
        }

        if (twoFactorStatus.Value.Enabled)
        {
            var challenge = await _twoFactorService.CreateSignInChallengeAsync(
              user.Id,
              signInTenantId,
              cancellationToken);
            if (!challenge.IsSuccess || challenge.Value is null)
            {
                return this.ToErrorResult<ProfileResponse>(challenge.Error!);
            }

            ClearAuthCookies();
            return Ok(challenge.Value);
        }

        var session = await CreateProfileAsync(user, cancellationToken, signInTenantId);
        return CompleteSignIn(session);
    }

    [HttpPost(ApiRoutes.AuthTwoFactorSignin)]
    [AllowAnonymous]
    [EnableRateLimiting("twoFactor")]
    public async Task<ActionResult<ProfileResponse>> VerifyTwoFactorSignin(
      [FromBody] TwoFactorSignInRequest request,
      CancellationToken cancellationToken)
    {
        var response = await _twoFactorService.VerifySignInAsync(
          request.TwoFactorToken,
          request.Token,
          cancellationToken);
        if (!response.IsSuccess || response.Value is null)
        {
            return this.ToErrorResult<ProfileResponse>(response.Error!);
        }

        if (response.Value.TenantId.HasValue &&
            !await _tenantMembershipService.IsActiveMemberAsync(
              response.Value.TenantId.Value,
              response.Value.User.Id,
              cancellationToken))
        {
            return this.UnauthorizedError();
        }

        var session = await CreateProfileAsync(
          response.Value.User,
          cancellationToken,
          response.Value.TenantId);
        return CompleteSignIn(session);
    }

    [HttpGet(ApiRoutes.AuthTwoFactorStatus)]
    [Authorize(Policy = Permissions.Settings.View)]
    [TenantScopeOptional]
    public async Task<ActionResult<TwoFactorStatusResponse>> GetTwoFactorStatus(
      CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue)
        {
            return this.UnauthorizedError();
        }

        var response = await _twoFactorService.GetStatusAsync(
          _currentUser.UserId.Value,
          cancellationToken);
        return response.IsSuccess
          ? Ok(response.Value)
          : this.ToErrorResult<TwoFactorStatusResponse>(response.Error!);
    }

    [HttpPost(ApiRoutes.AuthTwoFactorSetup)]
    [Authorize(Policy = Permissions.Settings.Update)]
    [TenantScopeOptional]
    [EnableRateLimiting("twoFactor")]
    public async Task<ActionResult<TwoFactorSetupResponse>> SetupTwoFactor(
      CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue)
        {
            return this.UnauthorizedError();
        }

        var response = await _twoFactorService.SetupAsync(
          _currentUser.UserId.Value,
          cancellationToken);
        return response.IsSuccess
          ? Ok(response.Value)
          : this.ToErrorResult<TwoFactorSetupResponse>(response.Error!);
    }

    [HttpPost(ApiRoutes.AuthTwoFactorEnable)]
    [Authorize(Policy = Permissions.Settings.Update)]
    [TenantScopeOptional]
    [EnableRateLimiting("twoFactor")]
    public async Task<ActionResult<TwoFactorStatusResponse>> EnableTwoFactor(
      [FromBody] TwoFactorCodeRequest request,
      CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue)
        {
            return this.UnauthorizedError();
        }

        var response = await _twoFactorService.EnableAsync(
          _currentUser.UserId.Value,
          request.Token,
          cancellationToken);
        if (response.IsSuccess)
            await _deviceSessions.RevokeAsync(_currentUser.UserId.Value, null, CurrentDeviceSessionId, cancellationToken);
        return response.IsSuccess
          ? Ok(response.Value)
          : this.ToErrorResult<TwoFactorStatusResponse>(response.Error!);
    }

    [HttpPost(ApiRoutes.AuthTwoFactorDisable)]
    [Authorize(Policy = Permissions.Settings.Update)]
    [TenantScopeOptional]
    [EnableRateLimiting("twoFactor")]
    public async Task<ActionResult<TwoFactorStatusResponse>> DisableTwoFactor(
      [FromBody] TwoFactorCodeRequest request,
      CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue)
        {
            return this.UnauthorizedError();
        }

        var response = await _twoFactorService.DisableAsync(
          _currentUser.UserId.Value,
          request.Token,
          cancellationToken);
        if (response.IsSuccess)
            await _deviceSessions.RevokeAsync(_currentUser.UserId.Value, null, CurrentDeviceSessionId, cancellationToken);
        return response.IsSuccess
          ? Ok(response.Value)
          : this.ToErrorResult<TwoFactorStatusResponse>(response.Error!);
    }

    [HttpGet("me")]
    [Authorize]
    [TenantScopeOptional]
    public async Task<ActionResult<CurrentProfileResponse>> Me(
      CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue)
        {
            return this.UnauthorizedError();
        }

        var response = await _userQueryService.GetByIdAsync(
          _currentUser.UserId.Value,
          cancellationToken);
        if (!response.IsSuccess || response.Value is null)
        {
            return this.ToErrorResult<CurrentProfileResponse>(response.Error!);
        }

        var currentTenantId = _currentUser.TenantId;
        if (currentTenantId.HasValue &&
            !await _tenantMembershipService.IsActiveMemberAsync(
                currentTenantId.Value,
                response.Value.Id,
                cancellationToken))
        {
            return this.ToErrorResult<CurrentProfileResponse>(TenantErrors.MembershipRequired);
        }

        var tenantId = currentTenantId ?? await _tenantMembershipService.GetDefaultActiveTenantIdAsync(
            response.Value.Id,
            cancellationToken);
        var access = await _userAccessService.GetAsync(response.Value.Id, tenantId, cancellationToken);
        return Ok(new CurrentProfileResponse(
          response.Value.Email,
          response.Value.FirstName,
          response.Value.LastName,
          response.Value.Id,
          access.Roles,
          access.Permissions,
          tenantId,
          response.Value.AvatarUrl));
    }

    // Signed-in only: permissions depend on the tenant now (roles per tenant, 2026-11-26), so a person must be able to
    // list and switch tenants whatever their roles in the current one.
    [HttpGet("tenant-memberships")]
    [Authorize]
    [TenantScopeOptional]
    public async Task<ActionResult<IReadOnlyList<TenantMembershipResponse>>> TenantMemberships(
      CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue)
        {
            return this.UnauthorizedError();
        }

        var memberships = await _tenantMembershipService.ListActiveByUserIdAsync(
          _currentUser.UserId.Value,
          cancellationToken);
        return Ok(memberships);
    }

    [HttpPost("tenant-context")]
    [Authorize]
    [TenantScopeOptional]
    public async Task<ActionResult<ProfileResponse>> SelectTenantContext(
      [FromBody] SelectTenantContextRequest request,
      CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue ||
            !await _tenantMembershipService.IsActiveMemberAsync(
              request.TenantId,
              _currentUser.UserId.Value,
              cancellationToken))
        {
            return this.UnauthorizedError();
        }

        var response = await _userQueryService.GetByIdAsync(
          _currentUser.UserId.Value,
          cancellationToken);
        if (!response.IsSuccess || response.Value is null)
        {
            return this.UnauthorizedError();
        }

        var credentials = await GetCurrentDeviceCredentialsAsync(cancellationToken);
        if (credentials is null) return this.UnauthorizedError();
        var session = await CreateProfileAsync(
          response.Value,
          cancellationToken,
          request.TenantId,
          credentials);
        return CompleteSignIn(session);
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<ActionResult<ProfileResponse>> Refresh(
      CancellationToken cancellationToken)
    {
        var refreshToken = ReadRefreshToken();

        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return this.UnauthorizedError();
        }

        var storedToken = await _deviceSessions.FindByRefreshAsync(
          refreshToken,
          cancellationToken);
        if (storedToken is null)
        {
            return this.UnauthorizedError();
        }

        if (!storedToken.User.IsActive || !storedToken.User.IsVerified)
        {
            return this.UnauthorizedError();
        }

        var response = await _userQueryService.GetByIdAsync(
          storedToken.UserId,
          cancellationToken);
        if (!response.IsSuccess || response.Value is null)
        {
            return this.UnauthorizedError();
        }

        if (!TryGetRequestedTenantId(out var requestedTenantId))
        {
            return this.ToErrorResult<ProfileResponse>(TenantErrors.InvalidTenantContext);
        }

        var tenantId = await _tenantAuthenticationService.GetTenantIdForAuthenticatedUserAsync(
          GetAuthenticationHost(),
          storedToken.UserId,
          AllowsDevelopmentLoopbackFallback(),
          cancellationToken,
          requestedTenantId);
        if (!tenantId.IsSuccess)
        {
            return this.ToErrorResult<ProfileResponse>(tenantId.Error!);
        }

        var rotated = await _deviceSessions.RotateAsync(storedToken, refreshToken, cancellationToken);
        if (rotated is null) return this.UnauthorizedError();
        var session = await CreateProfileAsync(response.Value, cancellationToken, tenantId.Value, rotated);
        return CompleteSignIn(session);
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var refreshToken = ReadRefreshToken();

        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            var device = await _deviceSessions.FindByRefreshAsync(refreshToken, cancellationToken);
            if (device is not null)
                await _deviceSessions.RevokeAsync(device.UserId, device.Id, null, cancellationToken);
            await _refreshTokenService.RevokeAsync(refreshToken, cancellationToken);
        }

        ClearAuthCookies();
        return NoContent();
    }

    [HttpGet("devices")]
    [Authorize(Policy = Permissions.Settings.View)]
    [TenantScopeOptional]
    [ProducesResponseType<IReadOnlyList<DeviceSessionResponse>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DeviceSessionResponse>>> Devices(CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue) return this.UnauthorizedError();
        return Ok(await _deviceSessions.ListAsync(_currentUser.UserId.Value, CurrentDeviceSessionId, cancellationToken));
    }

    [HttpGet("devices/trust-settings")]
    [Authorize(Policy = Permissions.Settings.View)]
    [TenantScopeOptional]
    [ProducesResponseType<Lumora.Core.Application.Features.Auth.Services.DeviceTrustSettingsResponse>(StatusCodes.Status200OK)]
    public ActionResult<Lumora.Core.Application.Features.Auth.Services.DeviceTrustSettingsResponse> DeviceTrustSettings() =>
        Ok(new Lumora.Core.Application.Features.Auth.Services.DeviceTrustSettingsResponse(_deviceSessions.TrustedIdleDays));

    [HttpPost("devices/current/trust")]
    [Authorize(Policy = Permissions.Settings.Update)]
    [TenantScopeOptional]
    [EnableRateLimiting("twoFactor")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> TrustCurrentDevice(CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue || !CurrentDeviceSessionId.HasValue)
            return this.UnauthorizedError();
        var token = ReadRefreshToken();
        if (string.IsNullOrEmpty(token)) return this.UnauthorizedError();
        var result = await _deviceSessions.TrustAsync(
            CurrentDeviceSessionId.Value, _currentUser.UserId.Value, token, cancellationToken);
        if (!result.IsSuccess) return this.ToErrorResult(result.Error!);
        var profile = await _userQueryService.GetByIdAsync(_currentUser.UserId.Value, cancellationToken);
        if (!profile.IsSuccess || profile.Value is null) return this.ToErrorResult(profile.Error!);
        var session = await CreateProfileAsync(profile.Value, cancellationToken, _currentUser.TenantId,
            new DeviceSessionCredentials(result.Value!, token));
        if (IsMobileClient())
            return Ok(ToMobileSession(session));
        SetAuthCookies(session);
        return NoContent();
    }

    [HttpDelete("devices/{id:guid}")]
    [Authorize(Policy = Permissions.Settings.Update)]
    [TenantScopeOptional]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokeDevice(Guid id, CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue) return this.UnauthorizedError();
        if (!await _deviceSessions.RevokeAsync(_currentUser.UserId.Value, id, null, cancellationToken))
            return NotFound();
        if (id == CurrentDeviceSessionId) ClearAuthCookies();
        return NoContent();
    }

    [HttpDelete("devices")]
    [Authorize(Policy = Permissions.Settings.Update)]
    [TenantScopeOptional]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RevokeAllDevices(CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue) return this.UnauthorizedError();
        await _deviceSessions.RevokeAsync(_currentUser.UserId.Value, null, null, cancellationToken);
        ClearAuthCookies();
        return NoContent();
    }

    private Guid? CurrentDeviceSessionId =>
        Guid.TryParse(User.FindFirst(ClaimNames.DeviceSessionId)?.Value, out var id) ? id : null;

    private async Task<DeviceSessionCredentials?> GetCurrentDeviceCredentialsAsync(CancellationToken cancellationToken)
    {
        var token = ReadRefreshToken();
        if (string.IsNullOrEmpty(token)) return null;
        var session = await _deviceSessions.FindByRefreshAsync(token, cancellationToken);
        return session is not null && session.Id == CurrentDeviceSessionId && session.UserId == _currentUser.UserId
            ? new(session, token) : null;
    }

    /// <summary>
    /// Native clients opt in with <c>X-Client-Platform: mobile</c>. Browsers always attach an
    /// <c>Origin</c> to these POST requests, so a request carrying one stays on the HttpOnly cookie
    /// contract; script on a web page therefore cannot switch a session into body-token mode.
    /// </summary>
    private bool IsMobileClient() =>
        string.Equals(
            Request.Headers[ApiHeaderNames.ClientPlatform].FirstOrDefault(),
            ApiHeaderNames.MobileClientPlatform,
            StringComparison.OrdinalIgnoreCase) &&
        string.IsNullOrEmpty(Request.Headers.Origin.FirstOrDefault());

    /// <summary>Mobile clients send the refresh token in a header and never receive auth cookies.</summary>
    private string? ReadRefreshToken() => IsMobileClient()
        ? Request.Headers[ApiHeaderNames.RefreshToken].FirstOrDefault()
        : Request.Cookies[AuthCookieNames.RefreshToken];

    private ActionResult CompleteSignIn(AuthSession session)
    {
        if (IsMobileClient())
            return Ok(ToMobileSession(session));
        SetAuthCookies(session);
        return Ok(session.Profile);
    }

    private MobileSessionResponse ToMobileSession(AuthSession session) => new(
        session.Profile,
        session.AccessToken,
        DateTime.UtcNow.AddMinutes(_jwtOptions.ExpireMinutes),
        session.RefreshToken,
        session.ExpiresAt);

    private void SetAuthCookies(AuthSession session)
    {
        var options = CreateCookieOptions();
        if (session.IsTrusted)
            options.Expires = DateTimeOffset.UtcNow.AddMinutes(_jwtOptions.ExpireMinutes);
        Response.Cookies.Append(AuthCookieNames.AccessToken, session.AccessToken, options);
        Response.Cookies.Append(AuthCookieNames.RefreshToken, session.RefreshToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = options.Secure,
            SameSite = options.SameSite,
            Path = "/",
            Expires = session.IsTrusted ? new DateTimeOffset(session.ExpiresAt, TimeSpan.Zero) : null
        });
    }

    private void ClearAuthCookies()
    {
        Response.Cookies.Delete(AuthCookieNames.AccessToken, CreateCookieOptions());
        Response.Cookies.Delete(AuthCookieNames.RefreshToken, CreateCookieOptions());
    }

    private CookieOptions CreateCookieOptions()
    {
        return new CookieOptions
        {
            HttpOnly = true,
            Secure = !_environment.IsDevelopment(),
            SameSite = SameSiteMode.Lax,
            Path = "/"
        };
    }

    private async Task<AuthSession> CreateProfileAsync(
      UserResponse user,
      CancellationToken cancellationToken,
      Guid? tenantIdOverride = null,
      DeviceSessionCredentials? credentials = null)
    {
        if (credentials is null)
        {
            var oldToken = ReadRefreshToken();
            var oldSession = string.IsNullOrEmpty(oldToken) ? null
                : await _deviceSessions.FindByRefreshAsync(oldToken, cancellationToken);
            if (oldSession is not null)
                await _deviceSessions.RevokeAsync(oldSession.UserId, oldSession.Id, null, cancellationToken);
            credentials = await _deviceSessions.CreateAsync(user.Id, Request.Headers.UserAgent.ToString(), cancellationToken);
        }
        var tenantId = tenantIdOverride ?? await _tenantMembershipService.GetDefaultActiveTenantIdAsync(
            user.Id,
            cancellationToken);
        var access = await _userAccessService.GetAsync(user.Id, tenantId, cancellationToken);
        var accessToken = _jwtTokenService.GenerateToken(
          user.Id,
          user.Email,
          access.Permissions,
          tenantId,
          credentials.Session.Id);

        var profile = new ProfileResponse(
          user.Email,
          user.FirstName,
          user.LastName,
          user.Id,
          access.Roles,
          access.Permissions,
          tenantId,
          user.AvatarUrl);

        return new AuthSession(profile, accessToken, credentials.RefreshToken,
            credentials.Session.IsTrusted, credentials.Session.ExpiresAt);
    }

    private bool AllowsDevelopmentLoopbackFallback() =>
      _environment.IsDevelopment() && IsLoopbackHost(GetAuthenticationHost());

    private string GetAuthenticationHost()
    {
        // A supplied tenant hint must be validated downstream, not replaced by a fallback.
        if (Request.Headers.TryGetValue(ApiHeaderNames.OriginUrl, out var originUrl))
        {
            return originUrl.ToString();
        }

        var origin = Request.Headers["Origin"].FirstOrDefault();
        return string.IsNullOrWhiteSpace(origin) ? Request.Host.Host : origin;
    }

    private bool TryGetRequestedTenantId(out Guid? tenantId)
    {
        var value = Request.Headers[ApiHeaderNames.TenantId].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(value))
        {
            tenantId = null;
            return true;
        }

        if (Guid.TryParse(value, out var parsedTenantId))
        {
            tenantId = parsedTenantId;
            return true;
        }

        tenantId = null;
        return false;
    }

    private static bool IsLoopbackHost(string host)
    {
        var candidate = host.Contains("://", StringComparison.Ordinal)
            ? host
            : $"{Uri.UriSchemeHttp}://{host}";
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var normalizedHost = uri.IdnHost.Trim('[', ']').TrimEnd('.');
        return normalizedHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(normalizedHost, out var address) && IPAddress.IsLoopback(address);
    }

    private sealed record AuthSession(
      ProfileResponse Profile,
      string AccessToken,
      string RefreshToken,
      bool IsTrusted,
      DateTime ExpiresAt);
}