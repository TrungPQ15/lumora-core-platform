using System.Text.Json;

namespace Lumora.Core.Application.Features.Notifications.Services;

// Reads and writes the parts of a notification's metadata the client may see.
public static class NotificationMetadata
{
    public const string LinkProperty = "link";
    public const string DataProperty = "data";
    public const int MaxValueLength = 200;

    public static JsonDocument Create(string link, IReadOnlyDictionary<string, string> data) =>
        JsonSerializer.SerializeToDocument(new Dictionary<string, object>
        {
            [LinkProperty] = link,
            [DataProperty] = data.ToDictionary(item => item.Key, item => Clip(item.Value))
        });

    // Only in-app paths: never another origin.
    public static string? Link(JsonDocument? metadata) =>
        metadata?.RootElement is { ValueKind: JsonValueKind.Object } root &&
        root.TryGetProperty(LinkProperty, out var link) && link.ValueKind == JsonValueKind.String &&
        link.GetString() is { } path && path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal) && !path.Contains('\\')
            ? path
            : null;

    public static IReadOnlyDictionary<string, string>? Data(JsonDocument? metadata)
    {
        if (metadata?.RootElement is not { ValueKind: JsonValueKind.Object } root ||
            !root.TryGetProperty(DataProperty, out var data) || data.ValueKind != JsonValueKind.Object)
            return null;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in data.EnumerateObject())
            if (item.Value.ValueKind == JsonValueKind.String) values[item.Name] = Clip(item.Value.GetString()!);
        return values;
    }

    private static string Clip(string value) => value.Length <= MaxValueLength ? value : value[..(MaxValueLength - 1)] + "…";
}
