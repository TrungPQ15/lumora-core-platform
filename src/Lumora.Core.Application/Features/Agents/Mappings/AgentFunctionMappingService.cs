using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Mappings;

public interface IAgentFunctionResolver
{
    /// <summary>Returns the mapped agent only when it can serve the function now; otherwise the function is disabled.</summary>
    Task<AgentFunctionTarget?> ResolveAsync(Guid tenantId, string functionKey, CancellationToken cancellationToken);
}

public interface IAgentFunctionMappingService
{
    Task<Result<AgentFunctionMappingsResponse>> GetAsync(CancellationToken cancellationToken);
    Task<Result<AgentFunctionMappingResponse>> UpdateAsync(
        string functionKey, UpdateAgentFunctionMappingRequest request, CancellationToken cancellationToken);
}

public sealed class AgentFunctionMappingService(
    IAgentFunctionMappingRepository mappings,
    IAgentRepository agents,
    IAgentProviderBindingRepository bindings,
    ITenantUserRepository membership,
    ICurrentUser currentUser,
    IAuditLogWriter auditLogWriter,
    TimeProvider timeProvider,
    AgentProductFunctionCatalog functionCatalog,
    ILogger<AgentFunctionMappingService> logger) : IAgentFunctionMappingService, IAgentFunctionResolver
{
    public async Task<AgentFunctionTarget?> ResolveAsync(
        Guid tenantId, string functionKey, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty || !functionCatalog.IsKnown(functionKey)) return null;
        var mapping = await mappings.GetAsync(tenantId, functionKey, cancellationToken);
        if (mapping is null) return null;
        var agent = await agents.GetByIdForTenantAsync(mapping.AgentId, tenantId, cancellationToken);
        if (agent is null) return null;
        var binding = await bindings.GetActiveByAgentForTenantAsync(
            agent.Id, tenantId, AgentProviderNames.MicrosoftFoundry, cancellationToken);
        return IsUsable(agent, binding, functionCatalog.RequiredModes[functionKey])
            ? new(agent.Id, agent.Name, agent.Instructions, binding!.ProviderAgentName ?? string.Empty, binding.ProviderAgentVersion,
                ModelOf(agent, mapping.ModelDeploymentId)?.DeploymentName ?? binding.ModelDeploymentName!, mapping.CreatedAt,
                AgentVoicePrices.Of(binding)?.ToUsagePrice())
            : null;
    }

    public async Task<Result<AgentFunctionMappingsResponse>> GetAsync(CancellationToken cancellationToken)
    {
        if (await GetScopeAsync(cancellationToken) is not (Guid tenantId, _))
            return Result<AgentFunctionMappingsResponse>.Failure(AgentErrors.TenantMembershipRequired);
        var candidates = new List<(AgentEntity Agent, AgentProviderBindingEntity? Binding)>();
        foreach (var agent in await agents.ListByTenantAsync(tenantId, null, cancellationToken))
        {
            if (agent.ArchivedAt is not null || agent.DeletionStartedAt is not null) continue;
            candidates.Add((agent, await bindings.GetActiveByAgentForTenantAsync(
                agent.Id, tenantId, AgentProviderNames.MicrosoftFoundry, cancellationToken)));
        }
        var current = await mappings.ListAsync(tenantId, cancellationToken);
        var functions = functionCatalog.RequiredModes.Select(pair =>
        {
            var mapping = current.SingleOrDefault(item => item.FunctionKey == pair.Key);
            var candidate = candidates.SingleOrDefault(item => item.Agent.Id == mapping?.AgentId);
            var model = candidate.Agent is null ? null
                : ModelOf(candidate.Agent, mapping?.ModelDeploymentId) ?? DefaultModelOf(candidate.Agent);
            return new AgentFunctionMappingResponse(pair.Key, pair.Value.ToString(), mapping?.AgentId,
                candidate.Agent?.Name, candidate.Agent is not null && IsUsable(candidate.Agent, candidate.Binding, pair.Value),
                mapping?.Version, mapping?.UpdatedAt,
                mapping?.ModelDeploymentId is not null && ModelOf(candidate.Agent!, mapping.ModelDeploymentId) is not null
                    ? mapping.ModelDeploymentId : null,
                model?.DisplayName);
        }).ToArray();
        return Result<AgentFunctionMappingsResponse>.Success(new(functions, candidates
            .OrderBy(item => item.Agent.Name, StringComparer.OrdinalIgnoreCase)
            .Select(item => new AgentFunctionCandidateResponse(item.Agent.Id, item.Agent.Name,
                item.Binding?.InteractionMode.ToString(),
                item.Agent.Status is AgentStatus.Ready or AgentStatus.Published &&
                item.Binding?.Status == AgentProviderBindingStatus.Ready,
                EnabledModels(item.Agent).Select(model => new AgentFunctionModelOption(model.AiModelDeployment.Id,
                    model.AiModelDeployment.DisplayName, model.AiModelDeployment.DeploymentName, model.IsDefault)).ToArray()))
            .ToArray()));
    }

    public async Task<Result<AgentFunctionMappingResponse>> UpdateAsync(
        string functionKey, UpdateAgentFunctionMappingRequest request, CancellationToken cancellationToken)
    {
        if (await GetScopeAsync(cancellationToken) is not (Guid tenantId, Guid userId))
            return Result<AgentFunctionMappingResponse>.Failure(AgentErrors.TenantMembershipRequired);
        if (!functionCatalog.RequiredModes.TryGetValue(functionKey, out var requiredMode))
            return Result<AgentFunctionMappingResponse>.Failure(AgentFunctionMappingErrors.UnknownFunction);
        var mapping = await mappings.GetAsync(tenantId, functionKey, cancellationToken);
        if ((mapping?.Version) != request.ExpectedVersion)
            return Result<AgentFunctionMappingResponse>.Failure(AgentFunctionMappingErrors.Conflict);

        AgentEntity? agent = null;
        if (request.AgentId is Guid agentId)
        {
            agent = await agents.GetByIdForTenantAsync(agentId, tenantId, cancellationToken);
            if (agent is null)
                return Result<AgentFunctionMappingResponse>.Failure(AgentErrors.NotFound);
            var binding = await bindings.GetActiveByAgentForTenantAsync(
                agentId, tenantId, AgentProviderNames.MicrosoftFoundry, cancellationToken);
            if (!IsUsable(agent, binding, requiredMode))
                return Result<AgentFunctionMappingResponse>.Failure(AgentFunctionMappingErrors.AgentNotUsable);
            if (request.ModelDeploymentId is Guid modelId && ModelOf(agent, modelId) is null)
                return Result<AgentFunctionMappingResponse>.Failure(AgentFunctionMappingErrors.ModelNotAvailable);
        }

        var now = timeProvider.GetUtcNow();
        Guid? previousAgentId = mapping?.AgentId;
        if (agent is null)
        {
            if (mapping is not null) mappings.Remove(mapping);
        }
        else if (mapping is null)
        {
            mapping = new AgentFunctionMappingEntity
            {
                TenantId = tenantId,
                FunctionKey = functionKey,
                AgentId = agent.Id,
                ModelDeploymentId = request.ModelDeploymentId,
                CreatedAt = now,
                UpdatedAt = now,
                UpdatedByUserId = userId
            };
            mappings.Add(mapping);
        }
        else
        {
            mapping.AgentId = agent.Id;
            mapping.ModelDeploymentId = request.ModelDeploymentId;
            mapping.UpdatedAt = now;
            mapping.UpdatedByUserId = userId;
        }

        if (!await mappings.SaveChangesAsync(cancellationToken))
            return Result<AgentFunctionMappingResponse>.Failure(AgentFunctionMappingErrors.Conflict);
        await AuditAsync(tenantId, userId, functionKey, previousAgentId, agent?.Id);
        return Result<AgentFunctionMappingResponse>.Success(agent is null
            ? new(functionKey, requiredMode.ToString(), null, null, false, null, null)
            : new(functionKey, requiredMode.ToString(), agent.Id, agent.Name, true, mapping!.Version, mapping.UpdatedAt,
                mapping.ModelDeploymentId, (ModelOf(agent, mapping.ModelDeploymentId) ?? DefaultModelOf(agent))?.DisplayName));
    }

    private static IEnumerable<AgentDeploymentModelEntity> EnabledModels(AgentEntity agent) =>
        agent.DeploymentModels.Where(model => model.IsEnabled && model.AiModelDeployment is { IsEnabled: true, DeletedAt: null });

    /// <summary>The chosen model when it is still one of the agent's enabled models; otherwise null.</summary>
    private static AiModelDeploymentEntity? ModelOf(AgentEntity agent, Guid? modelDeploymentId) =>
        modelDeploymentId is Guid id
            ? EnabledModels(agent).FirstOrDefault(model => model.AiModelDeploymentId == id)?.AiModelDeployment
            : null;

    private static AiModelDeploymentEntity? DefaultModelOf(AgentEntity agent) =>
        EnabledModels(agent).FirstOrDefault(model => model.IsDefault)?.AiModelDeployment;

    /// <summary>
    /// A ready agent in the function's mode with a model. A voice function also needs the provider's voice agent, which
    /// runs the call; a text function only uses the agent's model (text agents may run without a provider agent).
    /// </summary>
    internal static bool IsUsable(AgentEntity agent, AgentProviderBindingEntity? binding, AgentInteractionMode requiredMode) =>
        agent.ArchivedAt is null && agent.DeletionStartedAt is null &&
        agent.Status is AgentStatus.Ready or AgentStatus.Published &&
        binding is { IsActive: true, Status: AgentProviderBindingStatus.Ready } &&
        binding.InteractionMode == requiredMode &&
        (requiredMode != AgentInteractionMode.Voice || !string.IsNullOrWhiteSpace(binding.ProviderAgentName)) &&
        !string.IsNullOrWhiteSpace(binding.ModelDeploymentName);

    private async Task<(Guid TenantId, Guid UserId)?> GetScopeAsync(CancellationToken cancellationToken) =>
        currentUser is { IsAuthenticated: true, UserId: Guid userId, TenantId: Guid tenantId } &&
        await membership.IsActiveMemberAsync(tenantId, userId, cancellationToken)
            ? (tenantId, userId)
            : null;

    private async Task AuditAsync(Guid tenantId, Guid userId, string functionKey, Guid? previousAgentId, Guid? agentId)
    {
        try
        {
            await auditLogWriter.WriteAsync(new AuditLogEntry(
                tenantId, userId, AuditActions.AgentFunctionMappingUpdated, AuditEntityTypes.AgentFunctionMapping,
                agentId ?? previousAgentId, AuditOutcome.Succeeded, null, null, null,
                JsonSerializer.SerializeToDocument(new { functionKey, previousAgentId, agentId })), CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Agent mapping audit could not be written for {FunctionKey}.", functionKey);
        }
    }
}
