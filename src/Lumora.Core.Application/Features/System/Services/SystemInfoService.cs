using System.Reflection;

public class SystemInfoService : ISystemInfoService
{
    public SystemInfoResponse GetInfo()
    {
        // The product's host (its API or Functions worker), not Core: Core is shared by every product.
        var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();

        return new SystemInfoResponse(
            App: assembly.GetName().Name ?? "unknown",
            Status: "running",
            Version: assembly.GetName().Version?.ToString() ?? "unknown",
            Environment:
                Environment.GetEnvironmentVariable("AZURE_FUNCTIONS_ENVIRONMENT")
                ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
                ?? "unknown",
            UtcNow: DateTime.UtcNow
        );
    }
}