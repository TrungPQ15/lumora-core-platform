using Lumora.Core.Api.Constants;

namespace Lumora.Core.Api.Features.Auth.ExternalSignIn;

/// <summary>
/// A web app that serves the API under its own host (a rewrite of <c>/api</c>, production 2026-12-08) sends the
/// browser's host as <c>X-Forwarded-Host</c>. The provider's correlation cookie is then set on the web host, so the
/// provider must call back to the web host too, or the cookie is missing and every sign-in fails. For the external
/// sign-in routes only, this uses that host to build the callback address when it is an allowed CORS origin; any other
/// value is ignored, so a caller cannot choose where the provider sends its code.
/// </summary>
public sealed class ExternalSignInPublicHostMiddleware(RequestDelegate next, IConfiguration configuration)
{
    private static readonly PathString ExternalPath = new($"/{ApiRoutes.Auth}/external");

    public Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments(ExternalPath, StringComparison.OrdinalIgnoreCase) &&
            PublicHost(context.Request.Scheme, context.Request.Headers["X-Forwarded-Host"].ToString()) is { } host)
            context.Request.Host = host;
        return next(context);
    }

    private HostString? PublicHost(string scheme, string forwardedHosts)
    {
        if (string.IsNullOrWhiteSpace(forwardedHosts)) return null;
        var allowed = configuration.GetSection(ApiConfigurationKeys.CorsAllowedOrigins).GetChildren()
            .Select(section => section.Value?.Trim().TrimEnd('/'))
            .Where(origin => !string.IsNullOrEmpty(origin))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var value in forwardedHosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (allowed.Contains($"{scheme}://{value}")) return new HostString(value);
        }

        return null;
    }
}
