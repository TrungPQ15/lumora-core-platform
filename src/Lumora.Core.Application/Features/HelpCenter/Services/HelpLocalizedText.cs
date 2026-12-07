using System.Text.Json;
using Lumora.Core.Domain.Features.HelpCenter;

namespace Lumora.Core.Application.Features.HelpCenter.Services;

/// <summary>Reads and writes the locale-keyed jsonb text of help articles.</summary>
internal static class HelpLocalizedText
{
    public static IReadOnlyDictionary<string, string> Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>();
        }
    }

    /// <summary>Keeps supported locales with text, trimmed.</summary>
    public static string Write(IReadOnlyDictionary<string, string>? values) =>
        JsonSerializer.Serialize((values ?? new Dictionary<string, string>())
            .Where(pair => HelpCenterRules.Locales.Contains(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value.Trim()));

    public static string NormalizeLocale(string? locale) =>
        locale?.Split('-', '_')[0].ToLowerInvariant() is { } value && HelpCenterRules.Locales.Contains(value)
            ? value
            : "en";

    /// <summary>The text in <paramref name="locale"/>, else English, Vietnamese, then any locale.</summary>
    public static string Pick(IReadOnlyDictionary<string, string> values, string locale)
    {
        foreach (var key in new[] { locale, "en", "vi" })
            if (values.TryGetValue(key, out var text) && !string.IsNullOrWhiteSpace(text))
                return text;
        return values.Values.FirstOrDefault(text => !string.IsNullOrWhiteSpace(text)) ?? string.Empty;
    }

    /// <summary>The locale <see cref="Pick"/> uses, so the client can mark a fallback.</summary>
    public static string PickedLocale(IReadOnlyDictionary<string, string> values, string locale)
    {
        foreach (var key in new[] { locale, "en", "vi" })
            if (values.TryGetValue(key, out var text) && !string.IsNullOrWhiteSpace(text))
                return key;
        return values.FirstOrDefault(pair => !string.IsNullOrWhiteSpace(pair.Value)).Key ?? locale;
    }

    public static IReadOnlyList<string> MissingLocales(params IReadOnlyDictionary<string, string>[] fields) =>
        HelpCenterRules.Locales.Where(locale => fields.Any(field =>
            !field.TryGetValue(locale, out var text) || string.IsNullOrWhiteSpace(text))).ToArray();
}
