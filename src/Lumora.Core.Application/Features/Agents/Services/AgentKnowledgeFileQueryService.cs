using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AgentKnowledgeFileQueryService(
    IAgentRepository agentRepository,
    IAgentKnowledgeFileRepository knowledgeFileRepository) : IAgentKnowledgeFileQueryService
{
    public async Task<Result<IReadOnlyList<AgentKnowledgeFileResponse>>> ListAsync(
        Guid agentId,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        if (await agentRepository.GetByIdForTenantAsync(agentId, tenantId, cancellationToken) is null)
        {
            return Result<IReadOnlyList<AgentKnowledgeFileResponse>>.Failure(AgentErrors.NotFound);
        }

        var files = await knowledgeFileRepository.ListByTenantAndAgentAsync(
            tenantId,
            agentId,
            cancellationToken);

        return Result<IReadOnlyList<AgentKnowledgeFileResponse>>.Success(
            files.Where(file => file.Status != KnowledgeFileStatus.Deleted).Select(file => new AgentKnowledgeFileResponse(
                file.Id,
                file.AgentId,
                file.FileName,
                file.ContentType,
                file.SizeInBytes,
                file.Status,
                file.UploadedAt,
                file.IndexedAt,
                file.ErrorMessage)).ToArray());
    }
}