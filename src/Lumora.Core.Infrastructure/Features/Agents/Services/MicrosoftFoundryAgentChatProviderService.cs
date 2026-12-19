using System.Text;
using System.Runtime.CompilerServices;
using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.AI.Platform.Abstractions.Tools;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;

namespace Lumora.Core.Infrastructure.Features.Agents.Services;

public sealed class MicrosoftFoundryAgentChatProviderService(IAgentChatRuntime runtime) : IAgentChatProviderService
{
    public async IAsyncEnumerable<AgentChatProviderStreamEvent> StreamMessageAsync(
        AgentChatProviderRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var item in runtime.StreamAsync(
            MapRequest(request),
            cancellationToken))
        {
            yield return new AgentChatProviderStreamEvent(
                item.Text,
                item.ProviderConversationId,
                item.IsStarted,
                item.IsCompleted,
                item.Error,
                item.InputTokenCount,
                item.OutputTokenCount,
                item.ReasoningText,
                item.ToolCalls?.Select(call => new AgentChatToolCall(call.Id, call.Name, call.Arguments)).ToArray(),
                item.HostedToolCall is { } hosted
                    ? new AgentChatHostedToolCall(hosted.Id, hosted.Phase == AiHostedToolPhase.Completed, hosted.Code,
                        hosted.Logs, hosted.ImageOutputCount, hosted.Succeeded, hosted.ContainerId,
                        hosted.Kind switch
                        {
                            AiHostedToolKind.WebSearch => AgentHostedToolKind.WebSearch,
                            AiHostedToolKind.Mcp => AgentHostedToolKind.Mcp,
                            _ => AgentHostedToolKind.CodeInterpreter
                        }, hosted.Name)
                    : null,
                item.GeneratedFiles?.Select(file => new AgentChatGeneratedFile(file.ContainerId, file.FileId, file.FileName)).ToArray(),
                item.CachedInputTokenCount,
                item.CacheWriteInputTokenCount,
                item.WebSources?.Select(source => new AgentChatWebSource(source.Url, source.Title)).ToArray(),
                item.McpApprovalRequests?.Select(request => new AgentToolApprovalRequest(request.Id, request.ServerLabel, request.ToolName,
                    request.Arguments)).ToArray());
        }
    }

    public async Task<Result<AgentChatProviderResult>> SendMessageAsync(
        AgentChatProviderRequest request, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        var conversationId = request.ProviderConversationId;
        var completed = false;
        long? inputTokens = null;
        long? outputTokens = null;
        await foreach (var item in runtime.StreamAsync(
            MapRequest(request),
            cancellationToken))
        {
            if (item.Error is not null)
                return Result<AgentChatProviderResult>.Failure(AgentChatErrors.ProviderUnavailable);
            text.Append(item.Text);
            conversationId = item.ProviderConversationId ?? conversationId;
            if (item.IsCompleted)
            {
                completed = true;
                inputTokens = item.InputTokenCount;
                outputTokens = item.OutputTokenCount;
                break;
            }
        }
        if (!completed || string.IsNullOrWhiteSpace(conversationId) || string.IsNullOrWhiteSpace(text.ToString()))
            return Result<AgentChatProviderResult>.Failure(AgentChatErrors.ProviderUnavailable);
        return Result<AgentChatProviderResult>.Success(new(conversationId, text.ToString(), inputTokens, outputTokens));
    }

    private static FoundryChatRequest MapRequest(AgentChatProviderRequest request) =>
        new(request.ModelDeploymentName, request.Message, request.ProviderConversationId, request.Instructions,
            request.VectorStoreIds, (float?)request.Temperature, request.MaxOutputTokenCount,
            request.Attachments?.Select(x => new AiChatAttachment(x.Bytes, x.FileName, x.ContentType)).ToArray(),
            request.Tools?.Select(tool => new AiToolDefinition(tool.Name, AiToolType.Function, tool.Description, tool.Schema)).ToArray(),
            request.ToolResults?.Select(result => new AiToolResult(result.CallId, result.Content)).ToArray(),
            request.IncludeReasoningSummary,
            request.CodeInterpreterFileIds,
            request.ReasoningEffort,
            request.WebSearch,
            request.McpServers?.Select(server => new AiMcpServer(server.Label, server.Url, server.Description, server.Token,
                server.ReadOnlyOnly, server.AllowedTools.Count == 0 ? null : server.AllowedTools, server.Approval switch
                {
                    Lumora.Core.Domain.Entities.AgentConnectorApprovalMode.Ask => AiMcpApproval.Always,
                    Lumora.Core.Domain.Entities.AgentConnectorApprovalMode.Assisted => AiMcpApproval.ExceptReadOnly,
                    _ => AiMcpApproval.Never
                })).ToArray(),
            request.McpApprovals?.Select(decision => new AiMcpApprovalDecision(decision.RequestId, decision.Approved)).ToArray(),
            request.History);
}
