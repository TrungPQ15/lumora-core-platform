namespace Lumora.Core.Application.Features.Billing.Options;

/// <summary>
/// The merchant account that receives VietQR transfers and the bank-feed webhook key
/// (configuration section <c>Billing:BankTransfer</c>). The key is a secret: keep it out of committed files.
/// </summary>
public sealed class BankTransferOptions
{
    public const string SectionName = "Billing:BankTransfer";

    /// <summary>The bank's VietQR short name, for example "Vietcombank" or "MBBank".</summary>
    public string BankName { get; init; } = string.Empty;
    public string AccountNumber { get; init; } = string.Empty;
    /// <summary>The account holder as printed on the QR, without diacritics.</summary>
    public string AccountHolder { get; init; } = string.Empty;
    /// <summary>The API key SePay sends as <c>Authorization: Apikey &lt;key&gt;</c> (webhook authentication "API Key").</summary>
    public string WebhookApiKey { get; init; } = string.Empty;
    /// <summary>
    /// The secret key SePay signs each delivery with (webhook authentication "HMAC-SHA256", <c>whsec_…</c>), as
    /// SePay shows it. Set this or <see cref="WebhookApiKey"/>, at least 16 characters.
    /// </summary>
    public string WebhookSigningSecret { get; init; } = string.Empty;
    /// <summary>Two to five letters before the code; must match the provider's payment code structure.</summary>
    public string CodePrefix { get; init; } = "LMR";
    public int ExpiryMinutes { get; init; } = 30;
    /// <summary>
    /// The service that draws the VietQR image (it takes acc, bank, amount, des, template and holder). The web app
    /// shows QR images only from https://vietqr.app/img (a safety allowlist in billingContracts.ts): change both together.
    /// </summary>
    public string QrImageBaseUrl { get; init; } = "https://vietqr.app/img";
    /// <summary>The image layout that service offers, such as <c>compact</c>.</summary>
    public string QrTemplate { get; init; } = "compact";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(BankName) && !string.IsNullOrWhiteSpace(AccountNumber) &&
        !string.IsNullOrWhiteSpace(AccountHolder) &&
        (WebhookApiKey.Trim().Length >= 16 || WebhookSigningSecret.Trim().Length >= 16) &&
        CodePrefix.Length is >= 2 and <= 5 && CodePrefix.All(char.IsAsciiLetterUpper) &&
        ExpiryMinutes is >= 5 and <= 1440 &&
        Uri.TryCreate(QrImageBaseUrl, UriKind.Absolute, out var qr) && qr.Scheme == Uri.UriSchemeHttps;
}
