namespace Lumora.Core.Api.Features.Auth.ExternalSignIn;

/// <summary>
/// <c>ExternalAuth</c> configuration. A provider is enabled only when its credentials are set.
/// Keep secrets in user secrets or Key Vault, never in committed settings files.
/// </summary>
public sealed class ExternalAuthOptions
{
    public const string SectionName = "ExternalAuth";

    /// <summary>Return URLs allowed besides the CORS origins, for example a mobile deep link (<c>lumoralanguage://auth/external</c>).</summary>
    public List<string> AllowedReturnUrls { get; set; } = [];

    public OAuthClientOptions Google { get; set; } = new();
    public FacebookClientOptions Facebook { get; set; } = new();
    public MicrosoftClientOptions Microsoft { get; set; } = new();

    public IReadOnlyList<string> EnabledProviders()
    {
        var enabled = new List<string>();
        if (Google.IsConfigured) enabled.Add(Application.Features.Auth.ExternalLoginProviders.Google);
        if (Facebook.IsConfigured) enabled.Add(Application.Features.Auth.ExternalLoginProviders.Facebook);
        if (Microsoft.IsConfigured) enabled.Add(Application.Features.Auth.ExternalLoginProviders.Microsoft);
        return enabled;
    }
}

public class OAuthClientOptions
{
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;

    public virtual bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

public sealed class FacebookClientOptions
{
    public string AppId { get; set; } = string.Empty;
    public string AppSecret { get; set; } = string.Empty;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(AppId) && !string.IsNullOrWhiteSpace(AppSecret);
}

public sealed class MicrosoftClientOptions : OAuthClientOptions
{
    /// <summary><c>common</c> (default), <c>consumers</c>, <c>organizations</c> or a directory id.</summary>
    public string TenantId { get; set; } = "common";
}
