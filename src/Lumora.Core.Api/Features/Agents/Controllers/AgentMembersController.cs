using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Agents.Controllers;

[ApiController]
[Authorize(policy: Permissions.Agent.Chat)]
[Route(ApiRoutes.Agents)]
public sealed class AgentMembersController(
    IAgentMemberService memberService,
    ICurrentUser user,
    ICurrentTenantService tenant,
    ITenantMembershipService membership) : ControllerBase
{
    [HttpGet(ApiRoutes.AgentMembers)]
    [EndpointSummary("List the agent owner and invited members; requires the Manage role")]
    public async Task<ActionResult<IReadOnlyList<AgentMemberResponse>>> List(Guid agentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error)
            return this.ToErrorResult<IReadOnlyList<AgentMemberResponse>>(error);
        var result = await memberService.ListAsync(tenant.TenantId!.Value, user.UserId!.Value, agentId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<AgentMemberResponse>>(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentMemberCandidates)]
    [EndpointSummary("Search active workspace members who can be invited; requires the Owner role")]
    public async Task<ActionResult<IReadOnlyList<AgentMemberCandidateResponse>>> ListCandidates(
        Guid agentId, [FromQuery] string? search, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error)
            return this.ToErrorResult<IReadOnlyList<AgentMemberCandidateResponse>>(error);
        var result = await memberService.ListCandidatesAsync(
            tenant.TenantId!.Value, user.UserId!.Value, agentId, search, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<AgentMemberCandidateResponse>>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentMembers)]
    [EndpointSummary("Invite a workspace member to the agent with the Use, Manage or Owner role")]
    public async Task<ActionResult<AgentMemberResponse>> Add(
        Guid agentId, [FromBody] AddAgentMemberRequest request, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error)
            return this.ToErrorResult<AgentMemberResponse>(error);
        var result = await memberService.AddAsync(tenant.TenantId!.Value, user.UserId!.Value, agentId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentMemberResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.AgentMember)]
    [EndpointSummary("Change an invited member's agent role")]
    public async Task<ActionResult<AgentMemberResponse>> UpdateRole(
        Guid agentId, Guid memberUserId, [FromBody] UpdateAgentMemberRoleRequest request, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error)
            return this.ToErrorResult<AgentMemberResponse>(error);
        var result = await memberService.UpdateRoleAsync(
            tenant.TenantId!.Value, user.UserId!.Value, agentId, memberUserId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentMemberResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.AgentMember)]
    [EndpointSummary("Remove an invited member, or leave the agent yourself")]
    public async Task<IActionResult> Remove(Guid agentId, Guid memberUserId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error)
            return this.ToErrorResult(error);
        var result = await memberService.RemoveAsync(
            tenant.TenantId!.Value, user.UserId!.Value, agentId, memberUserId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentMemberDepartments)]
    [EndpointSummary("List the departments invited to the agent and their role")]
    public async Task<ActionResult<IReadOnlyList<AgentDepartmentGrantResponse>>> ListDepartments(Guid agentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error)
            return this.ToErrorResult<IReadOnlyList<AgentDepartmentGrantResponse>>(error);
        var result = await memberService.ListDepartmentsAsync(tenant.TenantId!.Value, user.UserId!.Value, agentId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<AgentDepartmentGrantResponse>>(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentMemberDepartmentCandidates)]
    [EndpointSummary("Search departments that can be invited to the agent")]
    public async Task<ActionResult<IReadOnlyList<AgentDepartmentCandidateResponse>>> ListDepartmentCandidates(
        Guid agentId, [FromQuery] string? search, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error)
            return this.ToErrorResult<IReadOnlyList<AgentDepartmentCandidateResponse>>(error);
        var result = await memberService.ListDepartmentCandidatesAsync(tenant.TenantId!.Value, user.UserId!.Value, agentId, search, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<AgentDepartmentCandidateResponse>>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentMemberDepartments)]
    [EndpointSummary("Invite a department: its members get the chosen role on the agent")]
    public async Task<ActionResult<AgentDepartmentGrantResponse>> AddDepartment(
        Guid agentId, [FromBody] AddAgentDepartmentRequest request, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error)
            return this.ToErrorResult<AgentDepartmentGrantResponse>(error);
        var result = await memberService.AddDepartmentAsync(tenant.TenantId!.Value, user.UserId!.Value, agentId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentDepartmentGrantResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.AgentMemberDepartment)]
    [EndpointSummary("Change an invited department's role")]
    public async Task<ActionResult<AgentDepartmentGrantResponse>> UpdateDepartmentRole(
        Guid agentId, Guid departmentId, [FromBody] UpdateAgentMemberRoleRequest request, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error)
            return this.ToErrorResult<AgentDepartmentGrantResponse>(error);
        var result = await memberService.UpdateDepartmentRoleAsync(
            tenant.TenantId!.Value, user.UserId!.Value, agentId, departmentId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentDepartmentGrantResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.AgentMemberDepartment)]
    [EndpointSummary("Remove a department's access to the agent")]
    public async Task<IActionResult> RemoveDepartment(Guid agentId, Guid departmentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(cancellationToken) is { } error)
            return this.ToErrorResult(error);
        var result = await memberService.RemoveDepartmentAsync(tenant.TenantId!.Value, user.UserId!.Value, agentId, departmentId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    private async Task<AppError?> ScopeErrorAsync(CancellationToken cancellationToken)
    {
        if (tenant.TenantId is null || tenant.TenantId == Guid.Empty) return AgentErrors.TenantContextRequired;
        if (user.UserId is null || user.UserId == Guid.Empty) return AgentErrors.UserContextRequired;
        return await membership.IsActiveMemberAsync(tenant.TenantId.Value, user.UserId.Value, cancellationToken)
            ? null : AgentErrors.TenantMembershipRequired;
    }
}
