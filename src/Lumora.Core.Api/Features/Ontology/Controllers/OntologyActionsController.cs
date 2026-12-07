using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Ontology.Actions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Ontology.Controllers;

// Running actions on a pack's objects, its action log, and revert. Access to the ontology is checked by the action service
// (Editor runs and reverts, Viewer may request an action that needs an owner's approval).
[ApiController]
[Authorize(Policy = Permissions.Ontology.View)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.OntologyPacks)]
public sealed class OntologyActionsController(IOntologyActionService actions, TenantRequestScope scope) : ControllerBase
{
    [HttpGet(ApiRoutes.OntologyPackActions)]
    [EndpointSummary("Action types of the latest published version and what the caller may do with each")]
    public async Task<ActionResult<ActionTypesResponse>> List(Guid packId, [FromQuery] string? objectType, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<ActionTypesResponse>(error);
        var result = await actions.ListActionTypesAsync(tenantId, userId, packId, objectType, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ActionTypesResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyPackActionApply)]
    [EndpointSummary("Run an action, or request it when it needs a workspace owner's approval")]
    public async Task<ActionResult<ActionResultResponse>> Apply(
        Guid packId, string actionType, [FromBody] ApplyActionRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<ActionResultResponse>(error);
        var result = await actions.ApplyAsync(tenantId, userId, packId, actionType, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ActionResultResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.OntologyPackActionProposals)]
    [EndpointSummary("Proposals of the pack the caller may see: approval requests, and the caller's own proposals")]
    public async Task<ActionResult<IReadOnlyList<ActionProposalResponse>>> Proposals(
        Guid packId, [FromQuery] OntologyActionProposalStatus? status, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<IReadOnlyList<ActionProposalResponse>>(error);
        var result = await actions.ListProposalsAsync(tenantId, userId, packId, status, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<ActionProposalResponse>>(result.Error!);
    }

    [HttpGet(ApiRoutes.OntologyPackActionLog)]
    [EndpointSummary("The pack's action log, newest first")]
    public async Task<ActionResult<ActionLogResponse>> Log(Guid packId, [FromQuery] Guid? before, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<ActionLogResponse>(error);
        var result = await actions.ListLogAsync(tenantId, userId, packId, before, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ActionLogResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyPackActionLogRevert)]
    [EndpointSummary("Revert an applied action when its objects have not changed since")]
    public async Task<ActionResult<ActionResultResponse>> Revert(Guid packId, Guid entryId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<ActionResultResponse>(error);
        var result = await actions.RevertAsync(tenantId, userId, packId, entryId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ActionResultResponse>(result.Error!);
    }
}

// Deciding a proposal: the person it was made for confirms an agent proposal; an owner approves an approval request.
[ApiController]
// Proposal cards live in chat: whoever chats with the agent confirms or rejects their own proposals; the action service
// still checks the workspace role the action needs.
[Authorize(Policy = Permissions.Agent.Chat)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.OntologyActionProposals)]
public sealed class OntologyActionProposalsController(IOntologyActionService actions, TenantRequestScope scope) : ControllerBase
{
    [HttpGet(ApiRoutes.OntologyActionProposalById)]
    public async Task<ActionResult<ActionProposalResponse>> Get(Guid proposalId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<ActionProposalResponse>(error);
        var result = await actions.GetProposalAsync(tenantId, userId, proposalId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ActionProposalResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyActionProposalConfirm)]
    [EndpointSummary("Confirm or approve a proposal; the action runs now")]
    public async Task<ActionResult<ActionResultResponse>> Confirm(Guid proposalId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<ActionResultResponse>(error);
        var result = await actions.ConfirmAsync(tenantId, userId, proposalId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ActionResultResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.OntologyActionProposalReject)]
    [EndpointSummary("Reject a proposal, or withdraw your own request")]
    public async Task<ActionResult<ActionProposalResponse>> Reject(Guid proposalId, CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<ActionProposalResponse>(error);
        var result = await actions.RejectAsync(tenantId, userId, proposalId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<ActionProposalResponse>(result.Error!);
    }
}
