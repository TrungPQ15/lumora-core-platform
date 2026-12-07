using System.Reflection;

public class SystemInfoService : ISystemInfoService
{
    public SystemInfoResponse GetInfo()
    {
        var assembly = Assembly.GetExecutingAssembly();

        return new SystemInfoResponse(
            App: "Lumora.Language.AI.Functions",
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