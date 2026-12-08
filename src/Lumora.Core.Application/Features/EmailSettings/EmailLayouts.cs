using Lumora.Core.Application.Common;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Lumora.Core.Application.Features.Branding;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.EmailSettings;

/// <summary>What a tenant's emails look like around the body: name, logo, accent colour and footer.</summary>
public sealed record EmailBranding(
    string WorkspaceName,
    string? LogoUrl = null,
    string AccentColor = EmailLayouts.DefaultAccentColor,
    string? SupportEmail = null,
    string? FooterText = null,
    string? PrivacyUrl = null,
    string? TermsUrl = null,
    // The square image beside the name when there is no logo (the Lumora mark); the name's initial without it.
    string? MarkUrl = null)
{
    public static EmailBranding Plain(string workspaceName) => new(workspaceName);
}

/// <summary>The layout (null = built-in) and branding an email is rendered with.</summary>
public sealed record EmailLook(string? LayoutHtml, EmailBranding Branding);

/// <summary>
/// The platform email layout: HTML with <c>{{slot}}</c> places filled when an email is sent. <c>{{body}}</c> must appear
/// exactly once; the other slots are optional.
/// </summary>
public static partial class EmailLayouts
{
    /// <summary>Lumora green, the brand colour of the web app and the landing page.</summary>
    public const string DefaultAccentColor = "#1a4d39";

    /// <summary>The near-black accent every workspace had before the brand colour became the default.</summary>
    public const string PreviousDefaultAccentColor = "#18181b";
    public const string Body = "body";

    /// <summary>The slots a layout can use, with what each one holds.</summary>
    public static readonly IReadOnlyList<(string Name, string Description)> Slots =
    [
        (Body, "The email's content."),
        ("subject", "The subject line."),
        ("preheader", "The preview text shown after the subject in the inbox."),
        ("brand", "The workspace logo, or its name when there is no logo."),
        ("brand_on_accent", "The brand for a header in the accent colour: the logo on a white tile, or the initial and the name."),
        ("workspace_name", "The workspace name."),
        ("accent_color", "The accent colour, such as #1a4d39."),
        ("accent_text", "The text colour that reads on the accent colour: #ffffff or #18181b."),
        ("accent_tint", "A light tint of the accent colour, for backgrounds."),
        ("support_email", "The support address, or nothing."),
        ("footer", "The footer text, support address and workspace name."),
        ("language", "The email's language code, such as vi."),
        ("privacy_url", "The address of the Privacy Policy, or nothing."),
        ("terms_url", "The address of the Terms of Use, or nothing.")
    ];

    public const string BuiltIn = """
        <!doctype html>
        <html lang="{{language}}">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{subject}}</title>
        <style>
        body{margin:0;background:#f4f4f5;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Arial,sans-serif;color:#18181b}
        .card{max-width:560px;margin:32px auto;background:#ffffff;border:1px solid #e4e4e7;border-radius:14px;overflow:hidden}
        .brand{background:{{accent_color}};color:{{accent_text}};font-size:20px;line-height:36px;font-weight:700;letter-spacing:-0.2px;padding:22px 32px}
        .content{padding:28px 32px 32px}
        h1{font-size:22px;line-height:30px;margin:0 0 16px}p{font-size:15px;line-height:24px;margin:0 0 16px}
        a{color:{{accent_color}}}
        a.button{display:inline-block;background:{{accent_color}};color:{{accent_text}};text-decoration:none;padding:12px 22px;border-radius:8px;font-weight:600}
        .code{display:inline-block;background:{{accent_tint}};color:#18181b;border-radius:10px;padding:10px 18px;font-size:28px;font-weight:700;letter-spacing:6px}
        .muted{color:#71717a;font-size:13px;line-height:20px}
        .footer{max-width:560px;margin:0 auto 32px;text-align:center;color:#a1a1aa;font-size:12px;line-height:18px}
        .footer a{color:#71717a}
        .footer .brand-line{font-weight:700}
        </style>
        </head>
        <body>
        <div style="display:none;max-height:0;overflow:hidden;opacity:0">{{preheader}}</div>
        <div class="card"><div class="brand" style="background:{{accent_color}};color:{{accent_text}};padding:22px 32px">{{brand_on_accent}}</div><div class="content">{{body}}</div></div>
        <div class="footer">{{footer}}</div>
        </body>
        </html>
        """;

    private static readonly IReadOnlyDictionary<string, (string Privacy, string Terms)> LegalLabels =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["en"] = ("Privacy Policy", "Terms of Use"),
            ["vi"] = ("Chính sách quyền riêng tư", "Điều khoản sử dụng"),
            ["ja"] = ("プライバシーポリシー", "利用規約"),
            ["ko"] = ("개인정보 처리방침", "이용약관"),
            ["zh"] = ("隐私政策", "使用条款")
        };

    private static readonly IReadOnlyDictionary<string, string> HelpLabels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["en"] = "Need help? Write to",
        ["vi"] = "Cần hỗ trợ? Gửi thư tới",
        ["ja"] = "お問い合わせ先:",
        ["ko"] = "문의:",
        ["zh"] = "需要帮助？请联系"
    };

    [GeneratedRegex(@"\{\{\s*([a-z][a-z0-9_]*)\s*\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex Slot();

    [GeneratedRegex("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex HexColor();

    public static bool IsColor(string? value) => value is not null && HexColor().IsMatch(value);

    /// <summary>The first problem with a layout, or null.</summary>
    public static AppError? Problem(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return AppError.Validation("EMAIL_LAYOUT_EMPTY", "The layout is empty.");
        if (html.Length > EmailLayoutVersionEntity.MaxHtmlLength) return AppError.Validation("EMAIL_LAYOUT_TOO_LONG", "The layout can have at most 100,000 characters.");
        var used = Slot().Matches(html).Select(match => match.Groups[1].Value).ToArray();
        var known = Slots.Select(slot => slot.Name).ToHashSet(StringComparer.Ordinal);
        if (used.FirstOrDefault(name => !known.Contains(name)) is { } unknown) return AppError.Validation("EMAIL_LAYOUT_UNKNOWN_SLOT", $"{{{{{unknown}}}}} is not a layout slot.", ("slot", $"{{{{{unknown}}}}}"));
        return used.Count(name => name == Body) == 1 ? null : AppError.Validation("EMAIL_LAYOUT_BODY_ONCE", "The layout must contain {{body}} exactly once.", ("slot", "{{body}}"));
    }

    /// <summary>Places a filled body in the layout. <paramref name="bodyHtml"/> is already safe HTML.</summary>
    public static string Apply(string? layoutHtml, string subject, string preheader, string bodyHtml, EmailBranding branding,
        string language)
    {
        var layout = layoutHtml is not null && Problem(layoutHtml) is null ? layoutHtml : BuiltIn;
        var name = WebUtility.HtmlEncode(branding.WorkspaceName);
        var accent = IsColor(branding.AccentColor) ? branding.AccentColor : DefaultAccentColor;
        var logo = branding.LogoUrl is { Length: > 0 } url ? WebUtility.HtmlEncode(url) : null;
        var brand = logo is not null
            ? $"<img src=\"{logo}\" alt=\"{name}\" height=\"40\" style=\"height:40px;max-width:220px;display:block\">"
            : BrandMark(branding.WorkspaceName, accent, branding.MarkUrl);
        // A logo is drawn for a light background, so on the accent colour it sits on a white tile.
        var brandOnAccent = logo is not null
            ? "<span style=\"display:inline-block;background:#ffffff;border-radius:10px;padding:8px 12px;line-height:0\">" +
              $"<img src=\"{logo}\" alt=\"{name}\" height=\"36\" style=\"height:36px;max-width:220px;display:block\"></span>"
            : HeaderMark(branding.WorkspaceName, accent, branding.MarkUrl);
        var support = branding.SupportEmail is { Length: > 0 } email ? WebUtility.HtmlEncode(email) : "";
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Body] = bodyHtml,
            ["subject"] = WebUtility.HtmlEncode(subject),
            ["preheader"] = WebUtility.HtmlEncode(preheader),
            ["brand"] = brand,
            ["brand_on_accent"] = brandOnAccent,
            ["workspace_name"] = name,
            ["accent_color"] = accent,
            ["accent_text"] = TextOn(accent),
            ["accent_tint"] = Tint(accent, 0.1),
            ["support_email"] = support,
            ["footer"] = FooterHtml(branding, language, accent),
            ["language"] = WebUtility.HtmlEncode(language),
            ["privacy_url"] = WebUtility.HtmlEncode(branding.PrivacyUrl ?? ""),
            ["terms_url"] = WebUtility.HtmlEncode(branding.TermsUrl ?? "")
        };
        return Slot().Replace(layout, match => values.TryGetValue(match.Groups[1].Value, out var value) ? value : string.Empty);
    }

    /// <summary>
    /// The brand without a logo: the name's first letter on an accent square, then the name in bold. Inline styles
    /// only, so mail clients that drop the style sheet still show it.
    /// </summary>
    public static string BrandMark(string workspaceName, string accentColor, string? markUrl = null)
    {
        var name = WebUtility.HtmlEncode(workspaceName);
        var initial = Initial(workspaceName);
        var accent = IsColor(accentColor) ? accentColor : DefaultAccentColor;
        if (Mark(markUrl) is { } mark)
            return mark + $"<span style=\"vertical-align:middle;font-size:20px;font-weight:700;color:#18181b\">{name}</span>";
        return $"<span style=\"display:inline-block;width:36px;height:36px;line-height:36px;border-radius:9px;background:{accent};" +
            "color:#ffffff;text-align:center;font-size:18px;font-weight:700;vertical-align:middle;margin-right:12px\">" +
            $"{initial}</span><span style=\"vertical-align:middle;font-size:20px;font-weight:700;color:#18181b\">{name}</span>";
    }

    /// <summary>
    /// The brand in the built-in layout's coloured header: the first letter on a square in the header's text colour, then
    /// the name in that colour.
    /// </summary>
    public static string HeaderMark(string workspaceName, string accentColor, string? markUrl = null)
    {
        var name = WebUtility.HtmlEncode(workspaceName);
        var accent = IsColor(accentColor) ? accentColor : DefaultAccentColor;
        var onAccent = TextOn(accent);
        if (Mark(markUrl) is { } mark)
            return mark + $"<span style=\"vertical-align:middle;font-size:20px;font-weight:700;color:{onAccent}\">{name}</span>";
        return $"<span style=\"display:inline-block;width:36px;height:36px;line-height:36px;border-radius:9px;background:{onAccent};" +
            $"color:{accent};text-align:center;font-size:18px;font-weight:800;vertical-align:middle;margin-right:12px\">" +
            $"{Initial(workspaceName)}</span><span style=\"vertical-align:middle;font-size:20px;font-weight:700;color:{onAccent}\">{name}</span>";
    }

    /// <summary>The stored accent, or the brand colour when none was chosen (the old near-black default counts as none).</summary>
    public static string AccentOrDefault(string? stored) =>
        IsColor(stored) && !string.Equals(stored, PreviousDefaultAccentColor, StringComparison.OrdinalIgnoreCase)
            ? stored!.ToLowerInvariant()
            : DefaultAccentColor;

    /// <summary>White or near-black, whichever reads better on <paramref name="hexColor"/> (WCAG contrast).</summary>
    public static string TextOn(string hexColor)
    {
        var luminance = Luminance(IsColor(hexColor) ? hexColor : DefaultAccentColor);
        var onWhite = 1.05 / (luminance + 0.05);
        var onDark = (luminance + 0.05) / (Luminance(PreviousDefaultAccentColor) + 0.05);
        return onWhite >= onDark ? "#ffffff" : "#18181b";
    }

    /// <summary><paramref name="hexColor"/> mixed with white; <paramref name="amount"/> is the share of the colour.</summary>
    public static string Tint(string hexColor, double amount)
    {
        var color = IsColor(hexColor) ? hexColor : DefaultAccentColor;
        int Mix(int offset) => (int)Math.Round(255 - (255 - Convert.ToInt32(color.Substring(offset, 2), 16)) * amount);
        return $"#{Mix(1):x2}{Mix(3):x2}{Mix(5):x2}";
    }

    private static double Luminance(string hexColor)
    {
        double Channel(int offset)
        {
            var value = Convert.ToInt32(hexColor.Substring(offset, 2), 16) / 255.0;
            return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    // An https image only: mail apps block anything else, and the address goes into an attribute.
    private static string? Mark(string? markUrl) =>
        Uri.TryCreate(markUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? $"<img src=\"{WebUtility.HtmlEncode(uri.AbsoluteUri)}\" alt=\"\" width=\"36\" height=\"36\" " +
              "style=\"display:inline-block;width:36px;height:36px;border-radius:9px;vertical-align:middle;margin-right:12px\">"
            : null;

    private static string Initial(string workspaceName) =>
        workspaceName.Trim() is { Length: > 0 } trimmed ? WebUtility.HtmlEncode(char.ToUpperInvariant(trimmed[0]).ToString()) : "L";

    /// <summary>The footer lines of the plain-text version.</summary>
    public static string FooterText(EmailBranding branding, string language)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(branding.FooterText)) lines.Add(branding.FooterText.Trim());
        if (!string.IsNullOrWhiteSpace(branding.SupportEmail)) lines.Add($"{HelpLabel(language)} {branding.SupportEmail}");
        if (Legal(language) is var (privacy, terms) && branding.PrivacyUrl is { } privacyUrl && branding.TermsUrl is { } termsUrl)
            lines.Add($"{privacy}: {privacyUrl}\n{terms}: {termsUrl}");
        lines.Add($"{branding.WorkspaceName} · Lumora");
        return string.Join('\n', lines);
    }

    private static string FooterHtml(EmailBranding branding, string language, string accent)
    {
        var builder = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(branding.FooterText))
            builder.Append("<p style=\"margin:0 0 8px\">")
                .Append(WebUtility.HtmlEncode(branding.FooterText.Trim()).ReplaceLineEndings("<br>")).Append("</p>");
        if (!string.IsNullOrWhiteSpace(branding.SupportEmail))
        {
            var email = WebUtility.HtmlEncode(branding.SupportEmail);
            builder.Append("<p style=\"margin:0 0 8px\">").Append(WebUtility.HtmlEncode(HelpLabel(language)))
                .Append(" <a href=\"mailto:").Append(email).Append("\">").Append(email).Append("</a></p>");
        }
        if (branding.PrivacyUrl is { } privacyUrl && branding.TermsUrl is { } termsUrl)
        {
            var (privacy, terms) = Legal(language);
            builder.Append("<p style=\"margin:0 0 8px\"><a href=\"").Append(WebUtility.HtmlEncode(privacyUrl)).Append("\">")
                .Append(WebUtility.HtmlEncode(privacy)).Append("</a> · <a href=\"").Append(WebUtility.HtmlEncode(termsUrl)).Append("\">")
                .Append(WebUtility.HtmlEncode(terms)).Append("</a></p>");
        }
        var line = TextOn(accent) == "#ffffff" ? accent : "#52525b";
        builder.Append("<p class=\"brand-line\" style=\"margin:0;color:").Append(line).Append(";font-weight:700\">")
            .Append(WebUtility.HtmlEncode(branding.WorkspaceName)).Append(" · Lumora</p>");
        return builder.ToString();
    }

    private static (string Privacy, string Terms) Legal(string language) =>
        LegalLabels.TryGetValue(language, out var labels) ? labels : LegalLabels[EmailTemplateCatalog.FallbackLanguage];

    /// <summary>The web app's legal pages for emails, or nulls without a public web address.</summary>
    public static (string? Privacy, string? Terms) LegalUrls(string? publicWebBaseUrl, string language) =>
        Uri.TryCreate(publicWebBaseUrl, UriKind.Absolute, out var origin)
            ? (new Uri(origin, $"/privacy?lang={language}").AbsoluteUri, new Uri(origin, $"/terms?lang={language}").AbsoluteUri)
            : (null, null);

    private static string HelpLabel(string language) =>
        HelpLabels.TryGetValue(language, out var label) ? label : HelpLabels[EmailTemplateCatalog.FallbackLanguage];
}

public interface IEmailLookResolver
{
    /// <summary>The current platform layout and the tenant's branding (or the plain Lumora look without a tenant).</summary>
    Task<EmailLook> ResolveAsync(TenantEntity? tenant, CancellationToken cancellationToken);
}

public sealed class EmailLookResolver(IEmailSettingsRepository repository, IEmailDeliveryService? delivery = null) : IEmailLookResolver
{
    public async Task<EmailLook> ResolveAsync(TenantEntity? tenant, CancellationToken cancellationToken)
    {
        var layout = (await repository.CurrentLayoutAsync(cancellationToken))?.Html;
        if (tenant is null)
            return new(layout, EmailBranding.Plain("Lumora") with
            {
                PrivacyUrl = Urls(null).Privacy,
                TermsUrl = Urls(null).Terms,
                MarkUrl = BrandingImages.DefaultLogoUrl
            });
        var settings = await repository.GetSettingsAsync(tenant.Id, track: false, cancellationToken);
        var urls = Urls(tenant.PreferredLanguage);
        return new(layout, Branding(tenant, settings, delivery?.PublicApiBaseUrl) with { PrivacyUrl = urls.Privacy, TermsUrl = urls.Terms });
    }

    private (string? Privacy, string? Terms) Urls(string? language) =>
        EmailLayouts.LegalUrls(delivery?.PublicWebBaseUrl,
            EmailTemplateCatalog.IsLanguage(language) ? language! : EmailTemplateCatalog.FallbackLanguage);

    public static EmailBranding Branding(TenantEntity tenant, EmailSettingsEntity? settings, string? publicApiBaseUrl)
    {
        var showLogo = settings?.ShowLogo ?? true;
        var logoPath = showLogo ? BrandingImages.TenantLogoUrl(tenant.Id, tenant.LogoBlobName) : null;
        // Mail clients need an absolute address: a public logo has one; an older logo is served by the API, and without
        // a public API address the name is shown instead.
        var logo = logoPath switch
        {
            null => null,
            _ when logoPath.StartsWith("https://", StringComparison.Ordinal) => logoPath,
            _ => Uri.TryCreate(publicApiBaseUrl, UriKind.Absolute, out var origin) ? new Uri(origin, logoPath).AbsoluteUri : null
        };
        return new(tenant.DisplayName ?? tenant.Name, logo,
            EmailLayouts.AccentOrDefault(settings?.AccentColor), settings?.SupportEmail, settings?.FooterText,
            MarkUrl: showLogo && logo is null ? BrandingImages.DefaultLogoUrl : null);
    }
}
