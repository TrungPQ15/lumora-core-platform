using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Services;

// Phase 14: a tenant's retention period for archived agents' files, as Settings shows and edits it. 0 means off.
public sealed record AgentRetentionSettingsResponse(int ArchivedAgentFileDays, DateTime? UpdatedAt);

public sealed record UpdateAgentRetentionSettingsRequest(int ArchivedAgentFileDays);

public interface IAgentFileRetentionService
{
    // Releases the files of agents archived longer than their tenant's period; returns how many agents were processed.
    Task<int> PurgeAsync(DateTime now, CancellationToken cancellationToken);

    Task<AgentRetentionSettingsResponse> GetSettingsAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<Result<AgentRetentionSettingsResponse>> UpdateSettingsAsync(Guid tenantId, Guid userId, UpdateAgentRetentionSettingsRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// Retention for archived agents (Phase 9, P9-D6; per tenant in Settings since Phase 14). Archiving is reversible, so files
/// stay while an agent is archived; an administrator may set a number of days after which the chat attachments and knowledge
/// entries of agents archived that long are released (provider files removed, bytes released when no other record uses them).
/// Conversations, runs and the agent itself are kept.
/// </summary>
public sealed class AgentFileRetentionService(
    IAgentRetentionRepository retention,
    IAgentChatAttachmentService attachments,
    IAgentKnowledgeFileDeletionService knowledge,
    IAuditLogWriter auditLogWriter,
    ILogger<AgentFileRetentionService> logger) : IAgentFileRetentionService
{
    public const int MaxDays = 3650;

    public async Task<int> PurgeAsync(DateTime now, CancellationToken cancellationToken)
    {
        var agents = await retention.ListArchivedWithFilesAsync(now, 20, cancellationToken);
        foreach (var (tenantId, agentId) in agents)
        {
            var released = await attachments.ReleaseForAgentAsync(tenantId, agentId, cancellationToken);
            var removed = 0;
            foreach (var id in await retention.ListLiveKnowledgeFileIdsAsync(tenantId, agentId, cancellationToken))
                if ((await knowledge.DeleteForRetentionAsync(tenantId, agentId, id, cancellationToken)).IsSuccess) removed++;
            logger.LogInformation("Retention released files of an archived agent. AgentId={AgentId}, Attachments={Attachments}, Knowledge={Knowledge}",
                agentId, released, removed);
        }
        return agents.Count;
    }

    public async Task<AgentRetentionSettingsResponse> GetSettingsAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var settings = await retention.GetSettingsAsync(tenantId, false, cancellationToken);
        return new(settings?.ArchivedAgentFileDays ?? 0, settings?.UpdatedAt);
    }

    public async Task<Result<AgentRetentionSettingsResponse>> UpdateSettingsAsync(Guid tenantId, Guid userId,
        UpdateAgentRetentionSettingsRequest request, CancellationToken cancellationToken)
    {
        if (request.ArchivedAgentFileDays is < 0 or > MaxDays)
            return Result<AgentRetentionSettingsResponse>.Failure(new AppError("AGENT_FILE_RETENTION_INVALID_DAYS",
                $"Choose 0 (off) or a number of days from 1 to {MaxDays}.", ErrorType.Validation).WithValues(("max", MaxDays)));
        var settings = await retention.GetSettingsAsync(tenantId, true, cancellationToken);
        if (settings is null)
        {
            settings = new AgentRetentionSettingsEntity { TenantId = tenantId };
            retention.AddSettings(settings);
        }
        var previous = settings.ArchivedAgentFileDays;
        settings.ArchivedAgentFileDays = request.ArchivedAgentFileDays;
        settings.UpdatedAt = DateTime.UtcNow;
        settings.UpdatedByUserId = userId;
        await retention.SaveChangesAsync(cancellationToken);
        try
        {
            await auditLogWriter.WriteAsync(new AuditLogEntry(tenantId, userId, AuditActions.AgentRetentionSettingsUpdated, AuditEntityTypes.Tenant,
                tenantId, AuditOutcome.Succeeded, null, null, null,
                JsonSerializer.SerializeToDocument(new { previous, days = request.ArchivedAgentFileDays })), CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Audit of a retention settings change failed. TenantId={TenantId}", tenantId);
        }
        return Result<AgentRetentionSettingsResponse>.Success(new(settings.ArchivedAgentFileDays, settings.UpdatedAt));
    }
}
