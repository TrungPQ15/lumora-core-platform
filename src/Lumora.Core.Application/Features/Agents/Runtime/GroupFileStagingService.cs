using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Runtime;

public interface IGroupFileStagingService
{
    // The group conversation's newest files, staged with the provider for files.analyze (Phase 9, P9-D1). Files that
    // cannot be read or uploaded are skipped and logged; provider file IDs are saved on the attachments.
    Task<IReadOnlyList<OntologyStagedFile>> StageAsync(Guid tenantId, Guid groupId, Guid conversationId, CancellationToken cancellationToken);
}

public sealed class GroupFileStagingService(
    IAgentGroupAttachmentRepository attachments,
    IChatAttachmentStorage storage,
    IProviderFileStagingClient provider,
    IUnitOfWork unitOfWork,
    ILogger<GroupFileStagingService> logger) : IGroupFileStagingService
{
    public async Task<IReadOnlyList<OntologyStagedFile>> StageAsync(Guid tenantId, Guid groupId, Guid conversationId,
        CancellationToken cancellationToken)
    {
        var candidates = (await attachments.ListForConversationsAsync(tenantId, groupId, [conversationId], cancellationToken))
            .Where(item => item.DeletedAt == null && item.Status == AgentChatAttachmentStatus.Attached && item.File.ETag != null)
            .OrderByDescending(item => item.CreatedAt).Take(ChatFileStagingService.MaxStagedFiles).ToArray();
        var staged = new List<OntologyStagedFile>(candidates.Length);
        var changed = false;
        foreach (var attachment in candidates)
        {
            if (attachment.ProviderFileId is null)
            {
                var uploaded = await UploadAsync(attachment, cancellationToken);
                if (uploaded is null) continue;
                attachment.ProviderFileId = uploaded;
                attachment.ProviderFileStagedAt = DateTime.UtcNow;
                changed = true;
            }
            staged.Add(new(attachment.Id, attachment.FileName, attachment.ContentType, attachment.ProviderFileId));
        }
        if (changed) await unitOfWork.SaveChangesAsync(cancellationToken);
        return staged;
    }

    private async Task<string?> UploadAsync(AgentGroupAttachmentEntity attachment, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await storage.ReadAsync(attachment.File.BlobName, attachment.File.ETag!, attachment.SizeBytes, cancellationToken);
            var result = await provider.UploadAsync(bytes, attachment.FileName, cancellationToken);
            if (result.IsSuccess) return result.Value;
            logger.LogWarning("Group file staging failed. AttachmentId={AttachmentId}, ErrorType={ErrorType}", attachment.Id, result.Error!.Code);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Group file staging failed. AttachmentId={AttachmentId}, ErrorType={ErrorType}", attachment.Id, exception.GetType().Name);
        }
        return null;
    }
}
