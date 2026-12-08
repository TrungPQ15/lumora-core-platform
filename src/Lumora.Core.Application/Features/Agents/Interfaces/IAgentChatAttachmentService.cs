using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public sealed record PreparedChatAttachment(AgentChatAttachmentEntity Attachment, ChatAttachmentContent Content);

public interface IAgentChatAttachmentService
{
    Task<Result<ChatAttachmentUploadResponse>> CreateAsync(
        Guid tenantId, Guid userId, Guid agentId, CreateChatAttachmentRequest request, CancellationToken cancellationToken);
    Task<Result<ChatAttachmentResponse>> VerifyAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, CancellationToken cancellationToken);
    Task<Result<ChatAttachmentContent>> DownloadAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, CancellationToken cancellationToken);
    // The workbook's sheets as derived CSV tables, for the attachment's owner (same checks as the download).
    Task<Result<IReadOnlyList<ChatAttachmentTableResponse>>> ListTablesAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, CancellationToken cancellationToken);
    // A text preview of a PDF or Word attachment (its extracted text), for the attachment's owner.
    Task<Result<ChatAttachmentTextResponse>> PreviewTextAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, CancellationToken cancellationToken);
    Task<Result<ChatAttachmentContent>> DownloadTableAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, Guid tableId, CancellationToken cancellationToken);
    // Short-lived read-only links, with the same checks as the downloads.
    Task<Result<ChatAttachmentLink>> LinkAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, CancellationToken cancellationToken);
    Task<Result<ChatAttachmentLink>> TableLinkAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, Guid tableId, CancellationToken cancellationToken);
    Task<Result<bool>> DeleteAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, CancellationToken cancellationToken);
    Task<Result<int>> CleanupAsync(Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<PreparedChatAttachment>>> PrepareAsync(
        SendAgentChatMessageCommand command, CancellationToken cancellationToken);
    // Deletes the attachments of deleted conversations, including copies staged for file analysis.
    // Retention (P9-D6): releases every live attachment of the agent, whoever uploaded it; returns how many.
    Task<int> ReleaseForAgentAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);
    Task DeleteForSessionsAsync(Guid tenantId, Guid userId, Guid agentId, IReadOnlyCollection<Guid> sessionIds,
        CancellationToken cancellationToken);
}
