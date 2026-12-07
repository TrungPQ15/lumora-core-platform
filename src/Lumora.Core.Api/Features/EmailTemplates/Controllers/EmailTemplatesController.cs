using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.EmailTemplates.Controllers;

/// <summary>
/// Email templates. <c>scope=tenant</c> (default) edits the current workspace's overrides, <c>scope=default</c> the
/// platform defaults; viewing needs CAN_VIEW_EMAIL_TEMPLATE, changes need the scope's manage permission.
/// </summary>
[ApiController]
[Authorize]
[Route(ApiRoutes.EmailTemplates)]
public sealed class EmailTemplatesController(IEmailTemplateService service, ICurrentTenantService currentTenant) : ControllerBase
{
    private Guid? TenantId => currentTenant.TenantId;

    [HttpGet]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("List the emails Lumora sends with each language's state in the scope")]
    public async Task<ActionResult<IReadOnlyList<EmailTemplateListItemResponse>>> List([FromQuery] EmailTemplateScope scope,
        CancellationToken cancellationToken) =>
        Ok(await service.ListAsync(scope, TenantId, cancellationToken));

    [HttpPost("{eventKey}/translate")]
    [Authorize(Policy = Permissions.Translation.Use)]
    [EndpointSummary("Translate one language into others with AI, as drafts")]
    public async Task<ActionResult<EmailTemplateTranslationResponse>> Translate(string eventKey, [FromQuery] EmailTemplateScope scope,
        TranslateEmailTemplateRequest request, CancellationToken cancellationToken) =>
        Respond(await service.TranslateAsync(scope, TenantId, eventKey, request, cancellationToken));

    [HttpPost("custom")]
    [Authorize(Policy = Permissions.EmailTemplate.Manage)]
    [EndpointSummary("Create a template of the workspace's own (for email campaigns)")]
    public async Task<ActionResult<EmailTemplateListItemResponse>> CreateCustom(SaveCustomEmailTemplateRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.CreateCustomAsync(TenantId, request, cancellationToken));

    [HttpPut("{eventKey}/name")]
    [Authorize(Policy = Permissions.EmailTemplate.Manage)]
    [EndpointSummary("Rename a template of the workspace's own")]
    public async Task<ActionResult<EmailTemplateListItemResponse>> RenameCustom(string eventKey, SaveCustomEmailTemplateRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.RenameCustomAsync(TenantId, eventKey, request, cancellationToken));

    [HttpGet("{eventKey}")]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("Read one email's variables and content per language in the scope")]
    public async Task<ActionResult<EmailTemplateDetailResponse>> Get(string eventKey, [FromQuery] EmailTemplateScope scope,
        CancellationToken cancellationToken) =>
        Respond(await service.GetAsync(scope, TenantId, eventKey, cancellationToken));

    [HttpPut("{eventKey}/{language}/draft")]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("Save the draft of one language (needs the scope's manage permission)")]
    public async Task<ActionResult<EmailTemplateDetailResponse>> SaveDraft(string eventKey, string language,
        [FromQuery] EmailTemplateScope scope, SaveEmailTemplateDraftRequest request, CancellationToken cancellationToken) =>
        Respond(await service.SaveDraftAsync(scope, TenantId, eventKey, language, request, cancellationToken));

    [HttpDelete("{eventKey}/{language}/draft")]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("Discard the draft of one language")]
    public async Task<ActionResult<EmailTemplateDetailResponse>> DiscardDraft(string eventKey, string language,
        [FromQuery] EmailTemplateScope scope, CancellationToken cancellationToken) =>
        Respond(await service.DiscardDraftAsync(scope, TenantId, eventKey, language, cancellationToken));

    [HttpPost("{eventKey}/{language}/publish")]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("Publish the draft of one language as a new version")]
    public async Task<ActionResult<EmailTemplateDetailResponse>> Publish(string eventKey, string language,
        [FromQuery] EmailTemplateScope scope, CancellationToken cancellationToken) =>
        Respond(await service.PublishAsync(scope, TenantId, eventKey, language, cancellationToken));

    [HttpDelete("{eventKey}/{language}")]
    [Authorize(Policy = Permissions.EmailTemplate.Manage)]
    [EndpointSummary("Remove this workspace's override of one language so it uses the default again")]
    public async Task<ActionResult<EmailTemplateDetailResponse>> RemoveOverride(string eventKey, string language,
        CancellationToken cancellationToken) =>
        Respond(await service.RemoveOverrideAsync(TenantId, eventKey, language, cancellationToken));

    [HttpGet("{eventKey}/{language}/versions")]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("List the published versions of one language")]
    public async Task<ActionResult<IReadOnlyList<EmailTemplateVersionResponse>>> Versions(string eventKey, string language,
        [FromQuery] EmailTemplateScope scope, CancellationToken cancellationToken) =>
        Respond(await service.ListVersionsAsync(scope, TenantId, eventKey, language, cancellationToken));

    [HttpPost("{eventKey}/{language}/versions/{version:int}/restore")]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("Copy a published version into the draft")]
    public async Task<ActionResult<EmailTemplateDetailResponse>> Restore(string eventKey, string language, int version,
        [FromQuery] EmailTemplateScope scope, CancellationToken cancellationToken) =>
        Respond(await service.RestoreVersionAsync(scope, TenantId, eventKey, language, version, cancellationToken));

    [HttpPost("{eventKey}/preview")]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("Render unsaved content with sample data, exactly as it would be sent")]
    public async Task<ActionResult<EmailTemplatePreviewResponse>> Preview(string eventKey, PreviewEmailTemplateRequest request,
        CancellationToken cancellationToken) =>
        Respond(await service.PreviewAsync(TenantId, eventKey, request, cancellationToken));

    [HttpPost("{eventKey}/test")]
    [Authorize(Policy = Permissions.EmailTemplate.View)]
    [EndpointSummary("Send unsaved content with sample data to up to 5 addresses (a real send)")]
    public async Task<ActionResult<EmailTemplateTestResponse>> SendTest(string eventKey, [FromQuery] EmailTemplateScope scope,
        SendEmailTemplateTestRequest request, CancellationToken cancellationToken) =>
        Respond(await service.SendTestAsync(scope, TenantId, eventKey, request, cancellationToken));

    private ActionResult<T> Respond<T>(Lumora.Core.Application.Common.Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<T>(result.Error!);
}
