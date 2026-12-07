namespace Lumora.Core.Application.Features.Agents.Commands;

public sealed record PromoteChatAttachmentCommand(Guid TenantId, Guid UserId, Guid AgentId, Guid AttachmentId);
