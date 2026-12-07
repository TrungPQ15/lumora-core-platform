namespace Lumora.Core.Infrastructure.Features.Billing.Options;

public sealed class StripeBillingOptions
{
    public string SecretKey { get; init; } = string.Empty;
    public string WebhookSecret { get; init; } = string.Empty;
    public string AppBaseUrl { get; init; } = string.Empty;

    private static readonly string[] TestKeyPrefixes = ["sk_test_", "rk_test_", "rkcs_test_"];

    public bool IsConfigured =>
        TestKeyPrefixes.Any(prefix => SecretKey.StartsWith(prefix, StringComparison.Ordinal)) &&
        WebhookSecret.StartsWith("whsec_", StringComparison.Ordinal) &&
        Uri.TryCreate(AppBaseUrl, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) &&
        uri.AbsolutePath == "/" && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);
}
