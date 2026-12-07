using Lumora.Core.Api.Constants;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Api.Features.Auth.ExternalSignIn;

/// <summary>
/// The provider callback redirects only to a web page on an allowed CORS origin, or to a return
/// URL configured exactly (mobile deep links), so tickets are never handed to another site.
/// </summary>
public sealed class ExternalReturnUrlValidator(IConfiguration configuration, IOptions<ExternalAuthOptions> options)
{
    public bool IsAllowed(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl) || returnUrl.Length > 2048 ||
            !Uri.TryCreate(returnUrl, UriKind.Absolute, out var uri) ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            return false;

        if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        {
            var origin = uri.GetLeftPart(UriPartial.Authority);
            if (AllowedOrigins().Any(allowed => string.Equals(allowed, origin, StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        var withoutQuery = uri.GetLeftPart(UriPartial.Path);
        return options.Value.AllowedReturnUrls.Any(allowed =>
            string.Equals(allowed.Trim(), withoutQuery, StringComparison.OrdinalIgnoreCase));
    }

    private IEnumerable<string> AllowedOrigins() =>
        configuration.GetSection(ApiConfigurationKeys.CorsAllowedOrigins).GetChildren()
            .Select(section => section.Value?.Trim().TrimEnd('/'))
            .Where(origin => !string.IsNullOrEmpty(origin))!;
}
