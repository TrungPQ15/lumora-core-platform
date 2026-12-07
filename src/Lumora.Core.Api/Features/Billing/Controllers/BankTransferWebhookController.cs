using Lumora.Core.Api.Middlewares;
using Lumora.Core.Api.Constants;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Controllers;

/// <summary>
/// Receives SePay bank-feed transactions (authenticated by <c>Authorization: Apikey &lt;key&gt;</c>). SePay
/// counts a delivery as done only for 200 with <c>{"success": true}</c>, so every recorded transaction gets
/// that answer, including duplicates and money Lumora cannot match.
/// </summary>
[ApiController]
[AllowAnonymous]
[AllowDuringMaintenance]
[Route(ApiRoutes.BankTransferWebhook)]
public sealed class BankTransferWebhookController(IBankTransferService transfers) : ControllerBase
{
    private const int MaxPayloadBytes = 32 * 1024;

    [HttpPost]
    [RequestSizeLimit(MaxPayloadBytes)]
    public async Task<IActionResult> Receive([FromBody] SePayTransaction? transaction,
        CancellationToken cancellationToken)
    {
        var result = await transfers.ProcessWebhookAsync(Request.Headers.Authorization.ToString(), transaction,
            HttpContext.TraceIdentifier, cancellationToken);
        if (result.IsSuccess)
            return Ok(new { success = true });
        return result.Error!.Type == Lumora.Core.Application.Errors.ErrorType.Unauthorized
            ? Unauthorized(new { success = false })
            : BadRequest(new { success = false });
    }
}
