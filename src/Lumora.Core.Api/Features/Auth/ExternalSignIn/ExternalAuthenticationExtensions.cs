using System.Threading.RateLimiting;
using Lumora.Core.Api.Constants;
using Lumora.Core.Application.Features.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Facebook;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authentication.MicrosoftAccount;
using Microsoft.AspNetCore.Authentication.OAuth;

namespace Lumora.Core.Api.Features.Auth.ExternalSignIn;

public static class ExternalAuthenticationExtensions
{
    /// <summary>Short-lived cookie that carries the provider identity from the callback to <c>complete</c>.</summary>
    public const string ExternalScheme = "Lumora.External";
    public const string RateLimitPolicy = "externalSignIn";

    public const string ReturnUrlItem = "lumora.returnUrl";
    public const string ChallengeItem = "lumora.codeChallenge";
    public const string ModeItem = "lumora.mode";
    public const string LinkUserItem = "lumora.linkUserId";

    public static string SchemeFor(string provider) => provider switch
    {
        ExternalLoginProviders.Google => GoogleDefaults.AuthenticationScheme,
        ExternalLoginProviders.Facebook => FacebookDefaults.AuthenticationScheme,
        ExternalLoginProviders.Microsoft => MicrosoftAccountDefaults.AuthenticationScheme,
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    public static string CallbackPath(string provider) => $"/{ApiRoutes.Auth}/external/callback/{provider}";

    /// <summary>Registers the providers that have credentials in <c>ExternalAuth</c>; the others stay off.</summary>
    public static IServiceCollection AddLumoraExternalSignIn(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var section = configuration.GetSection(ExternalAuthOptions.SectionName);
        var options = section.Get<ExternalAuthOptions>() ?? new ExternalAuthOptions();
        services.Configure<ExternalAuthOptions>(section);
        services.AddMemoryCache();
        services.AddSingleton<ExternalSignInTicketProtector>();
        services.AddSingleton<ExternalReturnUrlValidator>();
        services.AddRateLimiter(limiter => limiter.AddPolicy(RateLimitPolicy, context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 20,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true
                })));

        var authentication = services.AddAuthentication();
        authentication.AddCookie(ExternalScheme, cookie =>
        {
            cookie.Cookie.Name = "lumora_external";
            cookie.Cookie.HttpOnly = true;
            cookie.Cookie.SameSite = SameSiteMode.Lax;
            cookie.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            cookie.ExpireTimeSpan = TimeSpan.FromMinutes(5);
            cookie.SlidingExpiration = false;
        });

        if (options.Google.IsConfigured)
        {
            authentication.AddGoogle(google =>
            {
                Configure(google, ExternalLoginProviders.Google, options.Google.ClientId, options.Google.ClientSecret);
                google.ClaimActions.MapJsonKey(ExternalLoginClaims.EmailVerified, ExternalLoginClaims.EmailVerified);
            });
        }

        if (options.Facebook.IsConfigured)
        {
            authentication.AddFacebook(facebook =>
            {
                Configure(facebook, ExternalLoginProviders.Facebook, options.Facebook.AppId, options.Facebook.AppSecret);
                facebook.Fields.Add("first_name");
                facebook.Fields.Add("last_name");
            });
        }

        if (options.Microsoft.IsConfigured)
        {
            authentication.AddMicrosoftAccount(microsoft =>
            {
                Configure(microsoft, ExternalLoginProviders.Microsoft, options.Microsoft.ClientId, options.Microsoft.ClientSecret);
                var tenant = string.IsNullOrWhiteSpace(options.Microsoft.TenantId) ? "common" : options.Microsoft.TenantId.Trim();
                microsoft.AuthorizationEndpoint = $"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/authorize";
                microsoft.TokenEndpoint = $"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/token";
            });
        }

        return services;
    }

    private static void Configure(OAuthOptions oauth, string provider, string clientId, string clientSecret)
    {
        oauth.ClientId = clientId;
        oauth.ClientSecret = clientSecret;
        oauth.UsePkce = true;
        ConfigureRemote(oauth, provider);
    }

    private static void ConfigureRemote(OAuthOptions oauth, string provider)
    {
        oauth.SignInScheme = ExternalScheme;
        oauth.CallbackPath = CallbackPath(provider);
        oauth.SaveTokens = false;
        oauth.Events.OnAccessDenied = context =>
        {
            RedirectWithError(context.HttpContext, context.Properties, "cancelled");
            context.HandleResponse();
            return Task.CompletedTask;
        };
        oauth.Events.OnRemoteFailure = context =>
        {
            RedirectWithError(context.HttpContext, context.Properties, "failed");
            context.HandleResponse();
            return Task.CompletedTask;
        };
    }

    /// <summary>Sends the person back to the client with an error code; without a valid return URL the API answers 400.</summary>
    public static void RedirectWithError(HttpContext context, AuthenticationProperties? properties, string error)
    {
        var returnUrl = properties?.Items.TryGetValue(ReturnUrlItem, out var value) == true ? value : null;
        var validator = context.RequestServices.GetRequiredService<ExternalReturnUrlValidator>();
        if (!validator.IsAllowed(returnUrl))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        context.Response.Redirect($"{returnUrl}#externalError={Uri.EscapeDataString(error)}");
    }
}
