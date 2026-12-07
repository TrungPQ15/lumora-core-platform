using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Legal;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Legal.Controllers;

/// <summary>
/// The Privacy Policy and Terms of Use: anyone can read them; signed-in users see and record what they still have to
/// accept; CAN_MANAGE_LEGAL_DOCUMENTS edits and publishes them. Reading and accepting use the tenant of the request
/// (X-Tenant-Id or the token): its own documents when it published some, otherwise the platform's. Admin endpoints take
/// <c>scope=platform</c> (default) or <c>scope=tenant</c> (the current tenant's own documents).
/// </summary>
[ApiController]
[Route(ApiRoutes.Legal)]
public sealed class LegalDocumentsController(ILegalDocumentService service, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet("{kind}")]
    [AllowAnonymous]
    [EndpointSummary("Read the current (or a given) version of the Privacy Policy or Terms of Use")]
    public async Task<ActionResult<LegalDocumentResponse>> Get(string kind, [FromQuery] string? language, [FromQuery] int? version,
        CancellationToken cancellationToken)
    {
        if (!LegalCatalog.TryParseKind(kind, out var parsed)) return this.ToErrorResult<LegalDocumentResponse>(LegalErrors.NotFound);
        // Small and changed by publishing, so browsers check again every time.
        Response.Headers.CacheControl = "no-cache";
        return Respond(await service.GetPublicAsync(currentUser.TenantId, parsed, language, version, cancellationToken));
    }

    [HttpGet("pending")]
    [Authorize]
    [EndpointSummary("The documents the signed-in user still has to accept in the current tenant")]
    public async Task<ActionResult<IReadOnlyList<PendingLegalDocument>>> Pending([FromQuery] string? language,
        CancellationToken cancellationToken) =>
        currentUser.UserId is Guid userId
            ? Ok(await service.PendingAsync(userId, currentUser.TenantId, language, cancellationToken))
            : Unauthorized();

    [HttpPost("accept")]
    [Authorize]
    [EndpointSummary("Record that the signed-in user accepts the current versions in force in the current tenant")]
    public async Task<IActionResult> Accept(AcceptLegalDocumentsRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid userId) return Unauthorized();
        await service.AcceptAsync(userId, currentUser.TenantId, request.Kinds, cancellationToken);
        return NoContent();
    }

    [HttpGet("admin/{kind}")]
    [Authorize(Policy = Permissions.Legal.Manage)]
    [EndpointSummary("Read a document's drafts and published text per language")]
    public async Task<ActionResult<LegalDocumentAdminResponse>> Admin(string kind, [FromQuery] LegalDocumentScope scope,
        CancellationToken cancellationToken) =>
        LegalCatalog.TryParseKind(kind, out var parsed)
            ? Respond(await service.GetAdminAsync(scope, parsed, cancellationToken))
            : this.ToErrorResult<LegalDocumentAdminResponse>(LegalErrors.NotFound);

    [HttpPut("admin/{kind}/{language}/draft")]
    [Authorize(Policy = Permissions.Legal.Manage)]
    [EndpointSummary("Save the draft of one language")]
    public async Task<ActionResult<LegalDocumentAdminResponse>> SaveDraft(string kind, string language, SaveLegalDraftRequest request,
        [FromQuery] LegalDocumentScope scope, CancellationToken cancellationToken) =>
        LegalCatalog.TryParseKind(kind, out var parsed)
            ? Respond(await service.SaveDraftAsync(scope, parsed, language, request, cancellationToken))
            : this.ToErrorResult<LegalDocumentAdminResponse>(LegalErrors.NotFound);

    [HttpDelete("admin/{kind}/{language}/draft")]
    [Authorize(Policy = Permissions.Legal.Manage)]
    [EndpointSummary("Discard the draft of one language")]
    public async Task<ActionResult<LegalDocumentAdminResponse>> DiscardDraft(string kind, string language,
        [FromQuery] LegalDocumentScope scope, CancellationToken cancellationToken) =>
        LegalCatalog.TryParseKind(kind, out var parsed)
            ? Respond(await service.DiscardDraftAsync(scope, parsed, language, cancellationToken))
            : this.ToErrorResult<LegalDocumentAdminResponse>(LegalErrors.NotFound);

    [HttpPost("admin/{kind}/publish")]
    [Authorize(Policy = Permissions.Legal.Manage)]
    [EndpointSummary("Publish the drafts as a new version (optionally asking everyone to accept it)")]
    public async Task<ActionResult<LegalDocumentAdminResponse>> Publish(string kind, PublishLegalDocumentRequest request,
        [FromQuery] LegalDocumentScope scope, CancellationToken cancellationToken) =>
        LegalCatalog.TryParseKind(kind, out var parsed)
            ? Respond(await service.PublishAsync(scope, parsed, request, cancellationToken))
            : this.ToErrorResult<LegalDocumentAdminResponse>(LegalErrors.NotFound);

    [HttpDelete("admin/{kind}/tenant")]
    [Authorize(Policy = Permissions.Legal.Manage)]
    [EndpointSummary("Remove the current tenant's own document so it uses the platform's again")]
    public async Task<ActionResult<LegalDocumentAdminResponse>> RemoveTenantDocument(string kind, CancellationToken cancellationToken) =>
        LegalCatalog.TryParseKind(kind, out var parsed)
            ? Respond(await service.RemoveTenantDocumentAsync(parsed, cancellationToken))
            : this.ToErrorResult<LegalDocumentAdminResponse>(LegalErrors.NotFound);

    [HttpGet("admin/{kind}/versions")]
    [Authorize(Policy = Permissions.Legal.Manage)]
    [EndpointSummary("List a document's published versions")]
    public async Task<ActionResult<IReadOnlyList<LegalVersionResponse>>> Versions(string kind, [FromQuery] LegalDocumentScope scope,
        CancellationToken cancellationToken) =>
        LegalCatalog.TryParseKind(kind, out var parsed)
            ? Respond(await service.ListVersionsAsync(scope, parsed, cancellationToken))
            : this.ToErrorResult<IReadOnlyList<LegalVersionResponse>>(LegalErrors.NotFound);

    private ActionResult<T> Respond<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<T>(result.Error!);
}
