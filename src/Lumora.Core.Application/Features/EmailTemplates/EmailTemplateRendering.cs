using Lumora.Core.Application.Common;
using System.Net;
using System.Text.RegularExpressions;
using Lumora.Core.Application.Features.EmailSettings;

namespace Lumora.Core.Application.Features.EmailTemplates;

public sealed record RenderedEmail(string Subject, string Html, string Text);

/// <summary>
/// Turns template content into an email: <c>{{variable}}</c> placeholders are replaced (HTML-escaped in the body), and
/// the body is placed in the platform layout with the tenant's branding and a hidden preheader. A plain-text version is
/// derived for clients that do not show HTML.
/// </summary>
public static partial class EmailTemplateRendering
{
    [GeneratedRegex(@"\{\{\s*([a-z][a-z0-9_]*)\s*\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"<a\b[^>]*href\s*=\s*""([^""]*)""[^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Link();

    [GeneratedRegex(@"<(br|/p|/h[1-6]|/li|/tr|/div)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnd();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n\s*\n\s*\n+")]
    private static partial Regex BlankLines();

    /// <summary>The variable names used in a piece of content, in order of first use.</summary>
    public static IReadOnlyList<string> Placeholders(string? content) =>
        content is null ? [] : Placeholder().Matches(content).Select(match => match.Groups[1].Value).Distinct().ToArray();

    /// <summary>The first problem with draft content, or null: unknown variables and variables that must appear.</summary>
    public static AppError? Problem(EmailTemplateDefinition definition, string subject, string? preheader, string body)
    {
        var known = definition.Variables.Select(variable => variable.Name).ToHashSet(StringComparer.Ordinal);
        var used = Placeholders(subject).Concat(Placeholders(preheader)).Concat(Placeholders(body)).ToHashSet(StringComparer.Ordinal);
        if (used.FirstOrDefault(name => !known.Contains(name)) is { } unknown)
            return AppError.Validation("EMAIL_TEMPLATE_UNKNOWN_VARIABLE", $"{{{{{unknown}}}}} is not a variable of this email.", ("variable", $"{{{{{unknown}}}}}"));
        if (definition.Variables.FirstOrDefault(variable => variable.MustAppear && !used.Contains(variable.Name)) is { } missing)
            return AppError.Validation("EMAIL_TEMPLATE_MISSING_VARIABLE", $"The email must include {{{{{missing.Name}}}}}.", ("variable", $"{{{{{missing.Name}}}}}"));
        return null;
    }

    /// <summary>The required variables that have no value.</summary>
    public static IReadOnlyList<string> MissingValues(EmailTemplateDefinition definition, IReadOnlyDictionary<string, string> values) =>
        definition.Variables.Where(variable => variable.Required &&
                (!values.TryGetValue(variable.Name, out var value) || string.IsNullOrWhiteSpace(value)))
            .Select(variable => variable.Name).ToArray();

    public static RenderedEmail Render(EmailTemplateText content, IReadOnlyDictionary<string, string> values,
        string workspaceName, string language) =>
        Render(content, values, new EmailLook(null, EmailBranding.Plain(workspaceName)), language);

    /// <summary>Fills the content and places it in the layout with the tenant's branding.</summary>
    public static RenderedEmail Render(EmailTemplateText content, IReadOnlyDictionary<string, string> values, EmailLook look,
        string language)
    {
        var subject = Fill(content.Subject, values, escape: false).Trim();
        var preheader = Fill(content.Preheader, values, escape: false);
        var body = Fill(content.Body, values, escape: true);
        var html = EmailLayouts.Apply(look.LayoutHtml, subject, preheader, body, look.Branding, language);
        return new(subject, html, Text(body, look.Branding, language));
    }

    private static string Fill(string content, IReadOnlyDictionary<string, string> values, bool escape) =>
        Placeholder().Replace(content, match =>
        {
            var value = values.TryGetValue(match.Groups[1].Value, out var found) ? found : string.Empty;
            return escape ? WebUtility.HtmlEncode(value) : value;
        });

    private static string Text(string body, EmailBranding branding, string language)
    {
        var text = Link().Replace(body, match => $"{Tag().Replace(match.Groups[2].Value, string.Empty)} ({match.Groups[1].Value})");
        text = BlockEnd().Replace(text, "\n");
        text = WebUtility.HtmlDecode(Tag().Replace(text, string.Empty));
        text = string.Join('\n', text.Split('\n').Select(line => Spaces().Replace(line, " ").Trim()));
        text = BlankLines().Replace(text, "\n\n").Trim();
        return $"{branding.WorkspaceName}\n\n{text}\n\n{EmailLayouts.FooterText(branding, language)}\n";
    }
}
