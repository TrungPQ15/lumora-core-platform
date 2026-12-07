namespace Lumora.Core.Api.Startup;

/// <summary>Product-specific settings that Lumora Core needs at startup.</summary>
public sealed class LumoraCoreOptions
{
    /// <summary>The title of the OpenAPI document.</summary>
    public string ApiTitle { get; set; } = "Lumora API";

    /// <summary>
    /// The ASP.NET Core data protection application name. Keep it stable for a product: changing it
    /// makes data protected earlier (such as two-factor secrets) unreadable.
    /// </summary>
    public string DataProtectionApplicationName { get; set; } = "Lumora";
}
