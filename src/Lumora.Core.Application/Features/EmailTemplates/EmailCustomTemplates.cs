using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.EmailTemplates;

/// <summary>
/// A workspace's own templates (2026-11-28): written in Email templates, chosen by email campaigns. Each is an email
/// with the event key "custom.{id}" and the campaign variables, and starts from a short greeting in every language.
/// </summary>
public static class EmailCustomTemplates
{
    public const string Prefix = "custom.";

    public static string KeyOf(Guid id) => $"{Prefix}{id:N}";

    public static bool TryParse(string? eventKey, out Guid id)
    {
        id = Guid.Empty;
        return eventKey is not null && eventKey.StartsWith(Prefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(eventKey[Prefix.Length..], "N", out id);
    }

    /// <summary>What a campaign fills in for each recipient; none is required.</summary>
    public static readonly IReadOnlyList<EmailTemplateVariable> Variables =
    [
        new("first_name", false, false, "Lan"),
        new("recipient_name", false, false, "Lan Tran"),
        new("workspace_name", false, false, "Bike Rental Co")
    ];

    public static readonly IReadOnlyDictionary<string, EmailTemplateText> Starter = new Dictionary<string, EmailTemplateText>
    {
        ["en"] = new("News from {{workspace_name}}", "", "<h1>Hello {{first_name}},</h1>\n<p>Write your message here.</p>"),
        ["vi"] = new("Tin mới từ {{workspace_name}}", "", "<h1>Chào {{first_name}},</h1>\n<p>Viết nội dung của bạn ở đây.</p>"),
        ["ja"] = new("{{workspace_name}} からのお知らせ", "", "<h1>{{first_name}} さん、こんにちは</h1>\n<p>ここにメッセージを書いてください。</p>"),
        ["ko"] = new("{{workspace_name}} 소식", "", "<h1>{{first_name}}님, 안녕하세요</h1>\n<p>여기에 내용을 작성하세요.</p>"),
        ["zh"] = new("来自 {{workspace_name}} 的消息", "", "<h1>{{first_name}}，你好</h1>\n<p>在这里写下你的内容。</p>")
    };

    public static EmailTemplateDefinition Definition(EmailCustomTemplateEntity template) =>
        new(KeyOf(template.Id), template.Name, Variables, Starter);
}
