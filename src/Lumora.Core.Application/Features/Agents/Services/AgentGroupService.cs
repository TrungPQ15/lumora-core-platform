using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using FluentValidation;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AgentGroupService(
    IAgentGroupRepository groups,
    IAgentGroupAttachmentService attachments,
    IAgentAccessService access,
    IAgentProviderResourceCleanupService providerResources,
    IValidator<SaveAgentGroupRequest> validator,
    ILogger<AgentGroupService> logger) : IAgentGroupService
{
    public async Task<Result<IReadOnlyList<AgentGroupResponse>>> ListAsync(
        Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        var owned = await groups.ListForOwnerAsync(tenantId, userId, cancellationToken);
        var activity = await groups.GetLastActivityAsync(tenantId, userId, owned.Select(group => group.Id).ToArray(),
            cancellationToken);
        IReadOnlyList<AgentGroupResponse> items = owned
            .Select(group => AgentGroupMapping.Group(group, activity.TryGetValue(group.Id, out var last) ? last : null))
            .OrderByDescending(group => group.LastActivityAt ?? group.UpdatedAt)
            .ToArray();
        return Result<IReadOnlyList<AgentGroupResponse>>.Success(items);
    }

    public async Task<Result<AgentGroupResponse>> GetAsync(
        Guid tenantId, Guid userId, Guid groupId, CancellationToken cancellationToken)
    {
        var group = await groups.GetForOwnerAsync(groupId, tenantId, userId, cancellationToken);
        if (group is null) return Result<AgentGroupResponse>.Failure(AgentGroupErrors.NotFound);
        var activity = await groups.GetLastActivityAsync(tenantId, userId, [group.Id], cancellationToken);
        return Result<AgentGroupResponse>.Success(
            AgentGroupMapping.Group(group, activity.TryGetValue(group.Id, out var last) ? last : null));
    }

    public async Task<Result<AgentGroupResponse>> CreateAsync(
        Guid tenantId, Guid userId, SaveAgentGroupRequest request, CancellationToken cancellationToken)
    {
        if (await ValidateAsync(tenantId, userId, request, cancellationToken) is { } error)
            return Result<AgentGroupResponse>.Failure(error);
        var now = DateTime.UtcNow;
        var group = new AgentGroupEntity
        {
            TenantId = tenantId,
            OwnerUserId = userId,
            CreatedAt = now,
            UpdatedAt = now
        };
        Apply(group, request, now);
        await groups.AddGroupAsync(group, cancellationToken);
        await groups.SaveAsync(null, [], cancellationToken);
        groups.DiscardChanges();
        return await GetAsync(tenantId, userId, group.Id, cancellationToken);
    }

    public async Task<Result<AgentGroupResponse>> UpdateAsync(
        Guid tenantId, Guid userId, Guid groupId, SaveAgentGroupRequest request, CancellationToken cancellationToken)
    {
        var group = await groups.GetForOwnerAsync(groupId, tenantId, userId, cancellationToken);
        if (group is null) return Result<AgentGroupResponse>.Failure(AgentGroupErrors.NotFound);
        if (await ValidateAsync(tenantId, userId, request, cancellationToken) is { } error)
            return Result<AgentGroupResponse>.Failure(error);
        Apply(group, request, DateTime.UtcNow);
        await groups.SaveAsync(null, [], cancellationToken);
        groups.DiscardChanges();
        return await GetAsync(tenantId, userId, group.Id, cancellationToken);
    }

    public async Task<Result> DeleteAsync(Guid tenantId, Guid userId, Guid groupId, CancellationToken cancellationToken)
    {
        var group = await groups.GetForOwnerAsync(groupId, tenantId, userId, cancellationToken);
        if (group is null) return Result.Failure(AgentGroupErrors.NotFound);
        var conversations = await groups.ListConversationsForGroupAsync(tenantId, groupId, cancellationToken);
        var conversationIds = conversations.Select(conversation => conversation.Id).ToArray();
        var now = DateTime.UtcNow;
        await StopActiveRunsAsync(groups, tenantId, conversationIds, now, cancellationToken);
        foreach (var conversation in conversations)
        {
            conversation.DeletedAt = now;
            conversation.UpdatedAt = now;
        }
        group.DeletedAt = now;
        group.UpdatedAt = now;
        var providerIds = await groups.ListProviderConversationIdsAsync(tenantId, conversationIds, cancellationToken);
        await groups.SaveAsync(null, [], cancellationToken);
        await attachments.DeleteForGroupAsync(tenantId, groupId, cancellationToken);
        await CleanupProviderConversationsAsync(providerResources, logger, providerIds, cancellationToken);
        return Result.Success();
    }

    internal static async Task StopActiveRunsAsync(IAgentGroupRepository groups, Guid tenantId,
        IReadOnlyCollection<Guid> conversationIds, DateTime now, CancellationToken cancellationToken)
    {
        foreach (var run in await groups.ListActiveRunsAsync(tenantId, conversationIds, cancellationToken))
        {
            run.Status = AgentGroupRunStatus.Stopped;
            run.StopRequested = true;
            run.ActiveAgentId = null;
            run.PartialContent = null;
            run.LeaseOwner = null;
            run.UpdatedAt = now;
            run.CompletedAt = now;
        }
    }

    internal static async Task CleanupProviderConversationsAsync(IAgentProviderResourceCleanupService providerResources,
        ILogger logger, IReadOnlyList<string> providerIds, CancellationToken cancellationToken)
    {
        var failed = 0;
        foreach (var id in providerIds)
        {
            try
            {
                if (!await providerResources.DeleteConversationAsync(id, cancellationToken)) failed++;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed++;
            }
        }
        if (failed > 0)
            logger.LogWarning("Group provider conversation cleanup incomplete. Failed={Failed} Total={Total}",
                failed, providerIds.Count);
    }

    /// <summary>Every member must be chat-accessible to the caller, active and have a default Chat model.</summary>
    internal static async Task<AppError?> CheckMembersAsync(IAgentAccessService access, Guid tenantId, Guid userId,
        IEnumerable<AgentEntity> agents, CancellationToken cancellationToken)
    {
        foreach (var agent in agents)
        {
            var denied = await access.AuthorizeAsync(tenantId, userId, agent.Id, AgentAccessRequirement.Chat, cancellationToken);
            if (denied is not null || !AgentGroupMapping.IsUsable(agent))
                return AgentGroupErrors.MemberUnavailable(agent.Name);
        }
        return null;
    }

    private async Task<AppError?> ValidateAsync(
        Guid tenantId, Guid userId, SaveAgentGroupRequest request, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid) return AgentValidation.Error(validation);
        if (request.Members.All(member => member.AgentId != request.CoordinatorAgentId))
            return AgentGroupErrors.CoordinatorNotMember;
        var ids = request.Members.Select(member => member.AgentId).ToArray();
        var agents = await groups.GetAgentsAsync(tenantId, ids, cancellationToken);
        if (agents.Count != ids.Length) return AgentErrors.NotFound;
        return await CheckMembersAsync(access, tenantId, userId, ids.Select(id => agents.Single(agent => agent.Id == id)),
            cancellationToken);
    }

    private void Apply(AgentGroupEntity group, SaveAgentGroupRequest request, DateTime now)
    {
        group.Name = request.Name.Trim();
        group.Description = request.Description?.Trim() ?? "";
        group.CoordinatorAgentId = request.CoordinatorAgentId;
        group.UpdatedAt = now;
        var requested = request.Members.Select((member, index) => (member, index)).ToDictionary(item => item.member.AgentId);
        foreach (var existing in group.Members.Where(member => !requested.ContainsKey(member.AgentId)).ToArray())
        {
            group.Members.Remove(existing);
            groups.RemoveMember(existing);
        }
        foreach (var (agentId, (_, index)) in requested)
        {
            var current = group.Members.FirstOrDefault(item => item.AgentId == agentId);
            if (current is null)
            {
                current = new AgentGroupMemberEntity { TenantId = group.TenantId, GroupId = group.Id, AgentId = agentId };
                group.Members.Add(current);
            }
            current.SortOrder = index;
        }
    }
}
