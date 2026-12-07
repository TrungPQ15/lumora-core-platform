using Lumora.Core.Api.Middlewares;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Controllers;

[ApiController]
[AllowAnonymous]
[AllowDuringMaintenance]
[Route(ApiRoutes.StripeWebhooks)]
public sealed class StripeWebhooksController(IRecurringBillingService billing) : ControllerBase
{
    private const int MaxPayloadBytes = 256 * 1024;
    private const string SignatureHeader = "Stripe-Signature";

    /// <summary>Receives signed Stripe test-mode billing events.</summary>
    [HttpPost]
    [RequestSizeLimit(MaxPayloadBytes)]
    public async Task<IActionResult> Receive(CancellationToken cancellationToken)
    {
        if (!Request.Headers.TryGetValue(SignatureHeader, out var signature))
        {
            return BadRequest();
        }

        using var reader = new StreamReader(Request.Body);
        var payload = await reader.ReadToEndAsync(cancellationToken);
        var result = await billing.ProcessWebhookAsync(payload, signature.ToString(), cancellationToken);
        return result.IsSuccess ? Ok() : this.ToErrorResult(result.Error!);
    }
}
