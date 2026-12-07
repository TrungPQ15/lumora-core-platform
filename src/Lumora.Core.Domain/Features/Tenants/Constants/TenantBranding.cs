using System.Text.Json;

namespace Lumora.Core.Domain.Constants;

public static class TenantBranding
{
    public const string IconNameKey = "iconName";
    public const string BrainCircuit = "brain-circuit";

    public static string? GetIconName(JsonDocument? metadata)
    {
        if (metadata is null ||
            metadata.RootElement.ValueKind != JsonValueKind.Object ||
            !metadata.RootElement.TryGetProperty(IconNameKey, out var icon) ||
            icon.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return icon.GetString();
    }
}
