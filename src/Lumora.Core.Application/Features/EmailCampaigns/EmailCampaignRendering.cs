using System.Net;
using System.Text.RegularExpressions;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.EmailCampaigns;

/// <summary>
/// Turns a campaign's template (a workspace's own email template, EC-D4) into the email one person receives, in the
/// workspace's layout and branding. Promotions get an unsubscribe line under the template's content.
/// </summary>
public static class EmailCampaignRendering
{
    public const string FirstName = "first_name";
    public const string RecipientName = "recipient_name";
    public const string WorkspaceName = "workspace_name";

    public static IReadOnlyDictionary<string, string> Values(string? firstName, string? fullName, string email, string workspaceName)
    {
        var name = string.IsNullOrWhiteSpace(fullName) ? email : fullName.Trim();
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [FirstName] = string.IsNullOrWhiteSpace(firstName) ? name : firstName.Trim(),
            [RecipientName] = name,
            [WorkspaceName] = workspaceName
        };
    }

    /// <summary>Plain text with its placeholders filled (bell notices).</summary>
    public static string FillText(string? text, IReadOnlyDictionary<string, string> values) =>
        Regex.Replace(text ?? string.Empty, @"\{\{\s*([a-z][a-z0-9_]*)\s*\}\}",
            match => values.TryGetValue(match.Groups[1].Value, out var value) ? value : string.Empty);

    /// <summary>The text of an HTML body, for a short bell notice.</summary>
    public static string PlainText(string html, int maxLength = 280)
    {
        var text = WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, @"<(br|/p|/h[1-6]|/li|/div)\b[^>]*>", " "), "<[^>]+>", string.Empty));
        text = Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length <= maxLength ? text : $"{text[..(maxLength - 1)]}…";
    }

    /// <param name="unsubscribeUrl">Promotions: the person's own unsubscribe link ("#" in previews and tests).</param>
    public static RenderedEmail Render(EmailCampaignKind kind, EmailTemplateText content, IReadOnlyDictionary<string, string> values,
        EmailLook look, string language, string? unsubscribeUrl)
    {
        var body = content.Body;
        if (kind == EmailCampaignKind.Promotion)
        {
            var (why, action) = UnsubscribeLabels.TryGetValue(language, out var labels) ? labels : UnsubscribeLabels[EmailTemplateCatalog.FallbackLanguage];
            var link = unsubscribeUrl is null
                ? WebUtility.HtmlEncode(action)
                : $"<a href=\"{WebUtility.HtmlEncode(unsubscribeUrl)}\" style=\"color:#71717a;text-decoration:underline\">{WebUtility.HtmlEncode(action)}</a>";
            body += "\n<p style=\"margin:24px 0 0;font-size:12px;line-height:1.5;color:#71717a\">" +
                WebUtility.HtmlEncode(why).Replace("{workspace}", "{{workspace_name}}") + " " + link + "</p>";
        }
        return EmailTemplateRendering.Render(content with { Body = body }, values, look, language);
    }

    private static readonly Dictionary<string, (string Why, string Action)> UnsubscribeLabels = new(StringComparer.Ordinal)
    {
        ["en"] = ("You receive this promotion as a member of {workspace}.", "Unsubscribe from promotions"),
        ["vi"] = ("Bạn nhận email quảng bá này vì là thành viên của {workspace}.", "Hủy nhận email quảng bá"),
        ["ja"] = ("{workspace} のメンバーとしてこのお知らせを受け取っています。", "プロモーションの配信を停止"),
        ["ko"] = ("{workspace}의 구성원으로서 이 홍보 이메일을 받고 있습니다.", "홍보 이메일 수신 거부"),
        ["zh"] = ("您作为 {workspace} 的成员收到此推广邮件。", "退订推广邮件")
    };
}
