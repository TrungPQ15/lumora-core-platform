using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Api.Features.Ontology.Controllers;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.EmailCampaigns;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Lumora.Core.Api.Features.EmailCampaigns.Controllers;

/// <summary>
/// Email campaigns (2026-11-28): promotions and announcements to the workspace, departments or people. Reading needs
/// CAN_VIEW_EMAIL_CAMPAIGNS; every change needs CAN_SEND_EMAIL_CAMPAIGNS. Deleting goes through the trash
/// (kind "email-campaigns").
/// </summary>
[ApiController]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.EmailCampaigns)]
public sealed class EmailCampaignsController(IEmailCampaignService service, TenantRequestScope scope) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Permissions.EmailCampaign.View)]
    [EndpointSummary("List the workspace's email campaigns, with how many are in each status")]
    public Task<ActionResult<EmailCampaignPageResponse>> List([FromQuery] EmailCampaignStatus? status, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken cancellationToken = default) =>
        Run((tenantId, _) => service.ListAsync(tenantId, new EmailCampaignQuery(status, search, page, pageSize), cancellationToken), cancellationToken);

    [HttpGet("{id:guid}")]
    [Authorize(Policy = Permissions.EmailCampaign.View)]
    [EndpointSummary("Read a campaign")]
    public Task<ActionResult<EmailCampaignResponse>> Get(Guid id, CancellationToken cancellationToken) =>
        Run((tenantId, _) => service.GetAsync(tenantId, id, cancellationToken), cancellationToken);

    [HttpPost]
    [Authorize(Policy = Permissions.EmailCampaign.Send)]
    [EndpointSummary("Create a draft campaign")]
    public Task<ActionResult<EmailCampaignResponse>> Create(SaveEmailCampaignRequest request, CancellationToken cancellationToken) =>
        Run((tenantId, userId) => service.CreateAsync(tenantId, userId, request, cancellationToken), cancellationToken);

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Permissions.EmailCampaign.Send)]
    [EndpointSummary("Change a draft (a scheduled campaign goes back to draft)")]
    public Task<ActionResult<EmailCampaignResponse>> Update(Guid id, SaveEmailCampaignRequest request, CancellationToken cancellationToken) =>
        Run((tenantId, userId) => service.UpdateAsync(tenantId, userId, id, request, cancellationToken), cancellationToken);

    [HttpPost("audience")]
    [Authorize(Policy = Permissions.EmailCampaign.Send)]
    [EndpointSummary("Count how many people an audience reaches now")]
    public Task<ActionResult<EmailCampaignAudienceResponse>> Audience(EmailCampaignAudienceRequest request, CancellationToken cancellationToken) =>
        Run((tenantId, _) => service.CountAudienceAsync(tenantId, request, cancellationToken), cancellationToken);

    [HttpPost("preview")]
    [Authorize(Policy = Permissions.EmailCampaign.View)]
    [EndpointSummary("Render the email as you would receive it")]
    public Task<ActionResult<EmailCampaignPreviewResponse>> Preview(EmailCampaignPreviewRequest request, CancellationToken cancellationToken) =>
        Run((tenantId, userId) => service.PreviewAsync(tenantId, userId, request, cancellationToken), cancellationToken);

    [HttpPost("test")]
    [Authorize(Policy = Permissions.EmailCampaign.Send)]
    [EndpointSummary("Send the email to yourself as a test")]
    public Task<ActionResult<EmailCampaignPreviewResponse>> Test(EmailCampaignPreviewRequest request, CancellationToken cancellationToken) =>
        Run((tenantId, userId) => service.SendTestAsync(tenantId, userId, request, cancellationToken), cancellationToken);

    [HttpPost("{id:guid}/send")]
    [Authorize(Policy = Permissions.EmailCampaign.Send)]
    [EndpointSummary("Send now, or schedule with a time")]
    public Task<ActionResult<EmailCampaignResponse>> Send(Guid id, SendEmailCampaignRequest request, CancellationToken cancellationToken) =>
        Run((tenantId, userId) => service.SendAsync(tenantId, userId, id, request, cancellationToken), cancellationToken);

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = Permissions.EmailCampaign.Send)]
    [EndpointSummary("Stop a scheduled campaign, or the emails still waiting")]
    public Task<ActionResult<EmailCampaignResponse>> Cancel(Guid id, CancellationToken cancellationToken) =>
        Run((tenantId, userId) => service.CancelAsync(tenantId, userId, id, cancellationToken), cancellationToken);

    [HttpGet("templates")]
    [Authorize(Policy = Permissions.EmailCampaign.View)]
    [EndpointSummary("List the workspace's own templates a campaign can send")]
    public Task<ActionResult<IReadOnlyList<EmailCampaignTemplateOption>>> Templates(CancellationToken cancellationToken) =>
        Run((tenantId, _) => service.ListTemplatesAsync(tenantId, cancellationToken), cancellationToken);

    [HttpGet("people")]
    [Authorize(Policy = Permissions.EmailCampaign.Send)]
    [EndpointSummary("Search the members a campaign can be sent to")]
    public Task<ActionResult<IReadOnlyList<EmailCampaignPersonTarget>>> People([FromQuery] string? search, CancellationToken cancellationToken) =>
        Run((tenantId, _) => service.SearchPeopleAsync(tenantId, search, cancellationToken), cancellationToken);

    [HttpGet("departments")]
    [Authorize(Policy = Permissions.EmailCampaign.Send)]
    [EndpointSummary("List the departments a campaign can be sent to")]
    public Task<ActionResult<IReadOnlyList<EmailCampaignDepartmentTarget>>> Departments(CancellationToken cancellationToken) =>
        Run((tenantId, _) => service.ListDepartmentsAsync(tenantId, cancellationToken), cancellationToken);

    [HttpGet("{id:guid}/recipients")]
    [Authorize(Policy = Permissions.EmailCampaign.View)]
    [EndpointSummary("List who the campaign went to, and what happened")]
    public Task<ActionResult<PagedResult<EmailCampaignRecipientResponse>>> Recipients(Guid id, [FromQuery] EmailCampaignRecipientStatus? status,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken cancellationToken = default) =>
        Run((tenantId, _) => service.ListRecipientsAsync(tenantId, id, new EmailCampaignRecipientQuery(status, search, page, pageSize), cancellationToken),
            cancellationToken);

    // The signed-in person's own choice (Settings › Notifications), like the other notification preferences.
    [HttpGet("preference")]
    [Authorize(Policy = Permissions.Settings.View)]
    [EndpointSummary("Whether you receive this workspace's promotions")]
    public Task<ActionResult<EmailCampaignPreferenceResponse>> Preference(CancellationToken cancellationToken) =>
        Run((tenantId, userId) => service.GetPreferenceAsync(tenantId, userId, cancellationToken), cancellationToken);

    [HttpPut("preference")]
    [Authorize(Policy = Permissions.Settings.Update)]
    [EndpointSummary("Receive or stop this workspace's promotions")]
    public Task<ActionResult<EmailCampaignPreferenceResponse>> SetPreference(UpdateEmailCampaignPreferenceRequest request, CancellationToken cancellationToken) =>
        Run((tenantId, userId) => service.SetPreferenceAsync(tenantId, userId, request, cancellationToken), cancellationToken);

    private async Task<ActionResult<T>> Run<T>(Func<Guid, Guid, Task<Result<T>>> action, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<T>(error);
        var result = await action(tenantId, userId);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<T>(result.Error!);
    }
}

/// <summary>
/// The unsubscribe link in promotions (EC-D1), without signing in. The web page reads and confirms with a POST (so link
/// scanners that only GET change nothing); mail apps use the one-click POST of the List-Unsubscribe header.
/// </summary>
[ApiController]
[AllowAnonymous]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[EnableRateLimiting(RateLimitPolicies.PublicPricing)]
[Route(ApiRoutes.EmailUnsubscribe)]
public sealed class EmailUnsubscribeController(IEmailCampaignService service) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("What an unsubscribe link is for")]
    public async Task<ActionResult<EmailUnsubscribeResponse>> Describe([FromQuery] string token, CancellationToken cancellationToken) =>
        Respond(await service.DescribeUnsubscribeAsync(token, cancellationToken));

    [HttpPost]
    [EndpointSummary("Stop (or receive again) the workspace's promotions")]
    public async Task<ActionResult<EmailUnsubscribeResponse>> Change(EmailUnsubscribeRequest request, CancellationToken cancellationToken) =>
        Respond(await service.UnsubscribeAsync(request, cancellationToken));

    [HttpPost("one-click")]
    [Consumes("application/x-www-form-urlencoded", "multipart/form-data", "text/plain")]
    [EndpointSummary("One-click unsubscribe from a mail app (RFC 8058)")]
    public async Task<IActionResult> OneClick([FromQuery] string token, CancellationToken cancellationToken)
    {
        var result = await service.UnsubscribeAsync(new EmailUnsubscribeRequest(token), cancellationToken);
        return result.IsSuccess ? Ok() : this.ToErrorResult(result.Error!);
    }

    private ActionResult<T> Respond<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<T>(result.Error!);
}
