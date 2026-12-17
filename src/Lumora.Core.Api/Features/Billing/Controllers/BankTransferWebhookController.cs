using Lumora.Core.Api.Middlewares;
using Lumora.Core.Api.Constants;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Interfaces;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Controllers;

/// <summary>
/// Receives SePay bank-feed transactions, authenticated by an HMAC-SHA256 signature over the raw body
/// (<c>X-SePay-Signature</c>, <c>X-SePay-Timestamp</c>) or by <c>Authorization: Apikey &lt;key&gt;</c>. The body is
/// read as it arrived because the signature covers it byte for byte. SePay counts a delivery as done only for 200
/// with <c>{"success": true}</c>, so every recorded transaction gets that answer, including duplicates and money
/// Lumora cannot match.
/// </summary>
[ApiController]
[AllowAnonymous]
[AllowDuringMaintenance]
[Route(ApiRoutes.BankTransferWebhook)]
public sealed class BankTransferWebhookController(IBankTransferService transfers) : ControllerBase
{
    private const int MaxPayloadBytes = 32 * 1024;
    private const string SignatureHeader = "X-SePay-Signature";
    private const string TimestampHeader = "X-SePay-Timestamp";

    [HttpPost]
    [RequestSizeLimit(MaxPayloadBytes)]
    public async Task<IActionResult> Receive(CancellationToken cancellationToken)
    {
        string body;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8))
            body = await reader.ReadToEndAsync(cancellationToken);
        var delivery = new SePayWebhookDelivery(Request.Headers.Authorization.ToString(),
            Request.Headers[SignatureHeader].ToString(), Request.Headers[TimestampHeader].ToString(), body);
        var result = await transfers.ProcessWebhookAsync(delivery, HttpContext.TraceIdentifier, cancellationToken);
        if (result.IsSuccess)
            return Ok(new { success = true });
        return result.Error!.Type == Lumora.Core.Application.Errors.ErrorType.Unauthorized
            ? Unauthorized(new { success = false })
            : BadRequest(new { success = false });
    }
}
