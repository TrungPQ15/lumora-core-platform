namespace Lumora.Core.Application.Features.Agents.Services;

/// <summary>Conversation titles shared by direct and group chat: an AI-suggested title or a short readable fallback.</summary>
public static class ConversationTitles
{
    public const int FallbackLength = 60;
    public const int SuggestedLength = 80;

    /// <summary>The first message with whitespace collapsed, cut at a word boundary.</summary>
    public static string Fallback(string message)
    {
        var text = Collapse(message);
        if (text.Length <= FallbackLength) return text;
        var cut = text.LastIndexOf(' ', FallbackLength);
        return text[..(cut >= FallbackLength / 2 ? cut : FallbackLength)].TrimEnd(',', ';', ':', '-', ' ') + "…";
    }

    /// <summary>Normalizes a model-suggested title; returns null when it is unusable.</summary>
    public static string? Clean(string? suggestion)
    {
        if (string.IsNullOrWhiteSpace(suggestion)) return null;
        var text = Collapse(suggestion.Replace("**", "", StringComparison.Ordinal)).TrimStart('#', ' ');
        if (text.StartsWith("title:", StringComparison.OrdinalIgnoreCase)) text = text[6..];
        text = text.Trim('"', '\'', '`', '“', '”', '‘', '’', '«', '»', '*', ' ').TrimEnd('.', '。', ' ');
        if (text.Length == 0 || text.Length > SuggestedLength || text.Contains('{') || text.Contains('[')) return null;
        return text;
    }

    /// <summary>
    /// False when the title is written in a script the message never uses (for example Chinese characters for an
    /// English message). Models sometimes switch language when a message is mostly names, identifiers and numbers.
    /// </summary>
    public static bool UsesScriptsOf(string message, string title)
    {
        var allowed = Scripts(message);
        return Scripts(title).All(allowed.Contains);
    }

    private enum Script { Han, Kana, Hangul, Cyrillic, Greek, Arabic, Hebrew, Thai, Devanagari }

    // Latin and digits are left out: every language mixes them in through names and identifiers.
    private static HashSet<Script> Scripts(string text)
    {
        var found = new HashSet<Script>();
        foreach (var character in text)
        {
            if (!char.IsLetter(character)) continue;
            Script? script = character switch
            {
                >= '\u4E00' and <= '\u9FFF' or >= '\u3400' and <= '\u4DBF' or >= '\uF900' and <= '\uFAFF' => Script.Han,
                >= '\u3040' and <= '\u30FF' or >= '\u31F0' and <= '\u31FF' or >= '\uFF66' and <= '\uFF9F' => Script.Kana,
                >= '\uAC00' and <= '\uD7AF' or >= '\u1100' and <= '\u11FF' or >= '\u3130' and <= '\u318F' => Script.Hangul,
                >= '\u0400' and <= '\u04FF' => Script.Cyrillic,
                >= '\u0370' and <= '\u03FF' => Script.Greek,
                >= '\u0600' and <= '\u06FF' => Script.Arabic,
                >= '\u0590' and <= '\u05FF' => Script.Hebrew,
                >= '\u0E00' and <= '\u0E7F' => Script.Thai,
                >= '\u0900' and <= '\u097F' => Script.Devanagari,
                _ => null
            };
            if (script is { } value) found.Add(value);
        }
        // Japanese mixes kanji with kana: a message in kana also allows Han characters.
        if (found.Contains(Script.Kana)) found.Add(Script.Han);
        return found;
    }

    private static string Collapse(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(part => new string(part.Where(character => !char.IsControl(character)).ToArray()))
            .Where(part => part.Length > 0));
}
