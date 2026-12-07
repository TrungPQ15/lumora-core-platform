using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Text.Json;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Api.Constants;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Queries;
using Lumora.Core.Api.Features.Agents.Contracts;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Lumora.Core.Api.Features.Agents.Constants;

namespace Lumora.Core.Api.Features.Agents.Controllers;

[ApiController]
[Authorize]
[Route(ApiRoutes.Agents)]
public sealed class AgentsController(
    IAgentCommandService commandService,
    IAgentQueryService queryService,
    IAgentKnowledgeFileCommandService knowledgeFileCommandService,
    IAgentKnowledgeFileQueryService knowledgeFileQueryService,
    IAgentKnowledgeFileDeletionService knowledgeFileDeletionService,
    IAgentProviderBindingCommandService providerBindingCommandService,
    IAgentChatCommandService chatCommandService,
    IAgentChatQueryService chatQueryService,
    IAgentDeletionService deletionService,
    ICurrentUser currentUser,
    ICurrentTenantService currentTenant,
    ITenantMembershipService tenantMembershipService,
    IAgentAccessService agentAccess,
    ILogger<AgentsController> logger,
    Lumora.Core.Application.Features.Agents.Sessions.IAgentSessionPreviewService sessionPreview) : ControllerBase
{
    // 2026-11-27: the plugins of the chat's "@" picker: ready ones can be picked, the others need the person to connect or
    // turn them on under Settings › Plugins.
    [HttpGet(ApiRoutes.AgentChatPlugins)]
    [Authorize(policy: Permissions.Agent.Chat)]
    [EndpointSummary("The plugins this conversation can use and whether each is ready for you")]
    public async Task<ActionResult<IReadOnlyList<AgentChatPluginResponse>>> ChatPlugins([FromRoute] Guid agentId,
        [FromQuery] Guid? sessionId, CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
            return this.ToErrorResult<IReadOnlyList<AgentChatPluginResponse>>(scopeError!);
        if (await agentAccess.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.Chat, cancellationToken) is { } accessError)
            return this.ToErrorResult<IReadOnlyList<AgentChatPluginResponse>>(accessError);
        return Ok(await ChatPluginsAsync(tenantId, userId, agentId, sessionId, cancellationToken));
    }

    private Task<IReadOnlyList<AgentChatPluginResponse>> ChatPluginsAsync(Guid tenantId, Guid userId, Guid agentId, Guid? sessionId,
        CancellationToken cancellationToken) =>
        // Resolved only here: most chat requests pick no plugin.
        HttpContext.RequestServices.GetRequiredService<Lumora.Core.Application.Features.Agents.Plugins.IAgentPersonalPluginService>()
            .ListForChatAsync(tenantId, userId, agentId, sessionId, cancellationToken);

    // The plugins picked with "@": each must be one the conversation can use and ready for the person.
    private async Task<(IReadOnlyList<AgentPickedPlugin>? Plugins, Lumora.Core.Application.Common.AppError? Error)> PickedPluginsAsync(Guid tenantId, Guid userId, Guid agentId,
        Guid? sessionId, IReadOnlyList<Guid>? pluginIds, CancellationToken cancellationToken)
    {
        if (pluginIds is not { Count: > 0 }) return (null, null);
        var available = await ChatPluginsAsync(tenantId, userId, agentId, sessionId, cancellationToken);
        var picked = pluginIds.Distinct().Select(id => available.FirstOrDefault(plugin => plugin.ConnectorId == id)).ToArray();
        return picked.Any(plugin => plugin is not { Ready: true })
            ? (null, AgentPickedPluginErrors.NotReady)
            : (picked.Select(plugin => new AgentPickedPlugin(plugin!.Name, plugin.Description)).ToArray(), null);
    }

    // Runs the agent's inputs and variables as a new session would, for the agent editor's preview; no model is called.
    [HttpPost(ApiRoutes.AgentSessionPreview)]
    [Authorize(policy: Permissions.Agent.Update)]
    public async Task<ActionResult<Lumora.Core.Application.Features.Agents.Sessions.AgentSessionPreviewResponse>> PreviewSession(
        [FromRoute] Guid id,
        [FromBody] Lumora.Core.Application.Features.Agents.Sessions.AgentSessionPreviewRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
            return this.ToErrorResult<Lumora.Core.Application.Features.Agents.Sessions.AgentSessionPreviewResponse>(scopeError!);
        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return this.ToErrorResult<Lumora.Core.Application.Features.Agents.Sessions.AgentSessionPreviewResponse>(AgentErrors.TenantMembershipRequired);
        if (await agentAccess.AuthorizeAsync(tenantId, userId, id, AgentAccessRequirement.Update, cancellationToken) is { } accessError)
            return this.ToErrorResult<Lumora.Core.Application.Features.Agents.Sessions.AgentSessionPreviewResponse>(accessError);
        var result = await sessionPreview.PreviewAsync(tenantId, userId, id, request ?? new(), cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<Lumora.Core.Application.Features.Agents.Sessions.AgentSessionPreviewResponse>(result.Error!);
    }

    // What a selection of ontologies would give an agent, for the editor: name conflicts and what does not fit whole.
    [HttpPost(ApiRoutes.AgentOntologyCheck)]
    [Authorize(policy: Permissions.Agent.View)]
    public async Task<ActionResult<AgentOntologyCheckResponse>> CheckOntologies(
        [FromBody] AgentOntologyScopeRequest request,
        [FromServices] Lumora.Core.Application.Features.Agents.Services.IAgentOntologyScopeService ontologyScope,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
            return this.ToErrorResult<AgentOntologyCheckResponse>(scopeError!);
        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return this.ToErrorResult<AgentOntologyCheckResponse>(AgentErrors.TenantMembershipRequired);
        var result = await ontologyScope.CheckAsync(tenantId, userId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentOntologyCheckResponse>(result.Error!);
    }

    [HttpPost]
    [Authorize(policy: Permissions.Agent.Create)]
    public async Task<ActionResult<AgentResponse>> Create(
        [FromBody] CreateAgentRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
        {
            return this.ToErrorResult<AgentResponse>(scopeError!);
        }

        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
        {
            return this.ToErrorResult<AgentResponse>(AgentErrors.TenantMembershipRequired);
        }

        var result = await commandService.CreateAsync(
            new CreateAgentCommand(
                tenantId,
                userId,
                request.Name,
                request.Description,
                request.CategoryId,
                request.Instructions,
                request.DeploymentModels,
                request.Ontology,
                request.Metadata,
                request.Visibility,
                request.Functions,
                request.SessionSetup),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return this.ToErrorResult<AgentResponse>(result.Error!);
        }

        var created = await agentAccess.DescribeAsync(tenantId, userId, result.Value!, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpGet]
    [Authorize(policy: Permissions.Agent.View)]
    public async Task<ActionResult<IReadOnlyList<AgentListItemResponse>>> List(
        [FromQuery] string? searchTerm,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
        {
            return this.ToErrorResult<IReadOnlyList<AgentListItemResponse>>(scopeError!);
        }

        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
        {
            return this.ToErrorResult<IReadOnlyList<AgentListItemResponse>>(AgentErrors.TenantMembershipRequired);
        }

        var result = await queryService.ListAsync(
            new GetAgentsQuery(tenantId, searchTerm), cancellationToken);
        return result.IsSuccess
            ? Ok(await agentAccess.FilterManageableAsync(tenantId, userId, result.Value!, cancellationToken))
            : this.ToErrorResult<IReadOnlyList<AgentListItemResponse>>(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentById)]
    [Authorize(policy: Permissions.Agent.View)]
    public async Task<ActionResult<AgentResponse>> GetById(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
        {
            return this.ToErrorResult<AgentResponse>(scopeError!);
        }

        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
        {
            return this.ToErrorResult<AgentResponse>(AgentErrors.TenantMembershipRequired);
        }

        if (await agentAccess.AuthorizeAsync(tenantId, userId, id, AgentAccessRequirement.View, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<AgentResponse>(accessError);
        var result = await queryService.GetByIdAsync(
            new GetAgentByIdQuery(id, tenantId), cancellationToken);
        return result.IsSuccess
            ? Ok(await agentAccess.DescribeAsync(tenantId, userId, result.Value!, cancellationToken))
            : this.ToErrorResult<AgentResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.AgentById)]
    [Authorize(policy: Permissions.Agent.Update)]
    public async Task<ActionResult<AgentResponse>> Update(
        [FromRoute] Guid id,
        [FromBody] UpdateAgentRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
        {
            return this.ToErrorResult<AgentResponse>(scopeError!);
        }

        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
        {
            return this.ToErrorResult<AgentResponse>(AgentErrors.TenantMembershipRequired);
        }

        if (await agentAccess.AuthorizeAsync(tenantId, userId, id, AgentAccessRequirement.Update, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<AgentResponse>(accessError);
        var result = await commandService.UpdateAsync(
            new UpdateAgentCommand(
                id,
                tenantId,
                request.Name,
                request.Description,
                request.CategoryId,
                request.Instructions,
                request.DeploymentModels,
                request.Ontology,
                request.Metadata,
                request.Visibility,
                request.Functions,
                userId,
                request.SessionSetup),
            cancellationToken);
        return result.IsSuccess
            ? Ok(await agentAccess.DescribeAsync(tenantId, userId, result.Value!, cancellationToken))
            : this.ToErrorResult<AgentResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentProvision)]
    [Authorize(policy: Permissions.Agent.Provision)]
    public async Task<ActionResult<AgentProviderBindingResponse>> Provision(
        [FromRoute] Guid id,
        [FromBody] ProvisionAgentRequest? request,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
        {
            return this.ToErrorResult<AgentProviderBindingResponse>(scopeError!);
        }

        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
        {
            return this.ToErrorResult<AgentProviderBindingResponse>(AgentErrors.TenantMembershipRequired);
        }

        if (await agentAccess.AuthorizeAsync(tenantId, userId, id, AgentAccessRequirement.Provision, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<AgentProviderBindingResponse>(accessError);
        var result = await providerBindingCommandService.ProvisionAsync(
            new ProvisionAgentCommand(
                id,
                tenantId,
                request?.Provider ?? AgentProviderNames.MicrosoftFoundry,
                request?.EnableFileSearch ?? false,
                request?.InteractionMode,
                request?.ProviderAgentName,
                request?.ProviderAgentVersion,
                request?.VoicePrices),
            cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<AgentProviderBindingResponse>(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentChatModels)]
    [Authorize(policy: Permissions.Agent.Chat)]
    [EndpointSummary("List enabled Chat models assigned to an agent")]
    public async Task<ActionResult<IReadOnlyList<AgentChatModelResponse>>> ListChatModels(
        Guid agentId, CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
            return this.ToErrorResult<IReadOnlyList<AgentChatModelResponse>>(scopeError!);
        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return this.ToErrorResult<IReadOnlyList<AgentChatModelResponse>>(AgentErrors.TenantMembershipRequired);

        if (await agentAccess.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.Chat, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<IReadOnlyList<AgentChatModelResponse>>(accessError);
        var result = await chatQueryService.ListModelsAsync(tenantId, agentId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value)
            : this.ToErrorResult<IReadOnlyList<AgentChatModelResponse>>(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentChatSessions)]
    [Authorize(policy: Permissions.Agent.Chat)]
    [EndpointSummary("List the current user's agent conversations, newest activity first")]
    public async Task<ActionResult<AgentChatPageResponse<AgentChatSessionResponse>>> ListChatSessions(
        Guid agentId, CancellationToken cancellationToken, [FromQuery] string? cursor = null,
        [FromQuery] int pageSize = 30)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
            return this.ToErrorResult<AgentChatPageResponse<AgentChatSessionResponse>>(scopeError!);
        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return this.ToErrorResult<AgentChatPageResponse<AgentChatSessionResponse>>(AgentErrors.TenantMembershipRequired);

        if (await agentAccess.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.Chat, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<AgentChatPageResponse<AgentChatSessionResponse>>(accessError);
        var result = await chatQueryService.ListSessionsAsync(tenantId, userId, agentId, cursor, pageSize, cancellationToken);
        return result.IsSuccess ? Ok(result.Value)
            : this.ToErrorResult<AgentChatPageResponse<AgentChatSessionResponse>>(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentChatMessages)]
    [Authorize(policy: Permissions.Agent.Chat)]
    [EndpointSummary("Read a page of messages from the current user's conversation")]
    public async Task<ActionResult<AgentChatPageResponse<AgentChatMessageResponse>>> ListChatMessages(
        Guid agentId, Guid sessionId, CancellationToken cancellationToken, [FromQuery] string? cursor = null,
        [FromQuery] int pageSize = 50)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
            return this.ToErrorResult<AgentChatPageResponse<AgentChatMessageResponse>>(scopeError!);
        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return this.ToErrorResult<AgentChatPageResponse<AgentChatMessageResponse>>(AgentErrors.TenantMembershipRequired);

        if (await agentAccess.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.Chat, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<AgentChatPageResponse<AgentChatMessageResponse>>(accessError);
        var result = await chatQueryService.ListMessagesAsync(
            tenantId, userId, agentId, sessionId, cursor, pageSize, cancellationToken);
        return result.IsSuccess ? Ok(result.Value)
            : this.ToErrorResult<AgentChatPageResponse<AgentChatMessageResponse>>(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentChatRun)]
    [Authorize(policy: Permissions.Agent.Chat)]
    [EndpointSummary("Read the activity trace of one reply in the current user's conversation")]
    public async Task<ActionResult<AgentChatRunResponse>> GetChatRun(
        Guid agentId, Guid sessionId, Guid runId, CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
            return this.ToErrorResult<AgentChatRunResponse>(scopeError!);
        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return this.ToErrorResult<AgentChatRunResponse>(AgentErrors.TenantMembershipRequired);
        if (await agentAccess.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.Chat, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<AgentChatRunResponse>(accessError);
        var result = await chatQueryService.GetRunAsync(tenantId, userId, agentId, sessionId, runId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentChatRunResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentChat)]
    [Authorize(policy: Permissions.Agent.Chat)]
    public async Task<ActionResult<AgentChatResponse>> Chat(
        [FromRoute] Guid agentId,
        [FromBody] SendAgentChatMessageRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
        {
            return this.ToErrorResult<AgentChatResponse>(scopeError!);
        }

        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
        {
            return this.ToErrorResult<AgentChatResponse>(AgentErrors.TenantMembershipRequired);
        }

        if (await agentAccess.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.Chat, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<AgentChatResponse>(accessError);
        var (pickedPlugins, pluginError) = await PickedPluginsAsync(tenantId, userId, agentId, request.SessionId, request.PluginIds, cancellationToken);
        if (pluginError is not null) return this.ToErrorResult<AgentChatResponse>(pluginError);
        var result = await chatCommandService.SendMessageAsync(
            new SendAgentChatMessageCommand(
                agentId,
                tenantId,
                userId,
                request.SessionId,
                request.Message,
                request.AiModelDeploymentId,
                request.AttachmentIds,
                request.Inputs,
                request.ContinueAfterProposalId,
                Answers: request.Answers,
                Approvals: request.Approvals,
                PickedPlugins: pickedPlugins),
            cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<AgentChatResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentChatStream)]
    [Authorize(policy: Permissions.Agent.Chat)]
    public async Task<IActionResult> StreamChat(
        [FromRoute] Guid agentId,
        [FromBody] SendAgentChatMessageRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
        {
            return this.ToErrorResult(scopeError!);
        }

        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
        {
            return this.ToErrorResult(AgentErrors.TenantMembershipRequired);
        }

        if (await agentAccess.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.Chat, cancellationToken)
            is { } accessError)
            return this.ToErrorResult(accessError);
        var (pickedPlugins, pluginError) = await PickedPluginsAsync(tenantId, userId, agentId, request.SessionId, request.PluginIds, cancellationToken);
        if (pluginError is not null) return this.ToErrorResult(pluginError);
        var result = await chatCommandService.StreamMessageAsync(
            new SendAgentChatMessageCommand(
                agentId,
                tenantId,
                userId,
                request.SessionId,
                request.Message,
                request.AiModelDeploymentId,
                request.AttachmentIds,
                request.Inputs,
                request.ContinueAfterProposalId,
                Answers: request.Answers,
                Approvals: request.Approvals,
                PickedPlugins: pickedPlugins),
            cancellationToken);

        if (!result.IsSuccess)
        {
            return this.ToErrorResult(result.Error!);
        }

        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache, no-transform";
        Response.Headers["X-Accel-Buffering"] = "no";
        var correlationId = Activity.Current?.TraceId.ToString() ?? HttpContext.TraceIdentifier;
        Response.Headers["X-Correlation-ID"] = correlationId;
        await Response.StartAsync(cancellationToken);

        var events = result.Value!.GetAsyncEnumerator(cancellationToken);
        Task<bool>? nextEvent = null;
        try
        {
            nextEvent = events.MoveNextAsync().AsTask();
            using var heartbeatTimer = new PeriodicTimer(TimeSpan.FromSeconds(15));
            var heartbeat = heartbeatTimer.WaitForNextTickAsync(cancellationToken).AsTask();
            while (true)
            {
                var completedTask = await Task.WhenAny(nextEvent, heartbeat);
                if (completedTask == heartbeat)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await Response.WriteAsync(": keep-alive\n\n", cancellationToken);
                    await Response.Body.FlushAsync(cancellationToken);
                    heartbeat = heartbeatTimer.WaitForNextTickAsync(cancellationToken).AsTask();
                    continue;
                }

                if (!await nextEvent)
                {
                    break;
                }

                var streamEvent = events.Current;
                var eventName = streamEvent.Type switch
                {
                    AgentChatStreamEventType.Started => AgentChatStreamEventNames.Start,
                    AgentChatStreamEventType.Delta => AgentChatStreamEventNames.Delta,
                    AgentChatStreamEventType.Completed => AgentChatStreamEventNames.Complete,
                    AgentChatStreamEventType.Reasoning => AgentChatStreamEventNames.Reasoning,
                    AgentChatStreamEventType.ToolCallStarted => AgentChatStreamEventNames.ToolCallStarted,
                    AgentChatStreamEventType.ToolCallCompleted => AgentChatStreamEventNames.ToolCallCompleted,
                    AgentChatStreamEventType.ActionProposed => AgentChatStreamEventNames.ActionProposed,
                    _ => throw new InvalidOperationException("Unknown chat stream event.")
                };
                var payload = streamEvent.Type switch
                {
                    AgentChatStreamEventType.Started => (object)new
                    {
                        sessionId = streamEvent.SessionId,
                        userMessageId = streamEvent.UserMessageId,
                        createdAt = streamEvent.CreatedAt,
                        runId = streamEvent.RunId
                    },
                    AgentChatStreamEventType.Delta => new { text = streamEvent.Text },
                    AgentChatStreamEventType.Completed => new
                    {
                        assistantMessageId = streamEvent.AssistantMessageId,
                        createdAt = streamEvent.CreatedAt,
                        runId = streamEvent.RunId,
                        thinkingMs = streamEvent.ThinkingMs,
                        citations = streamEvent.Citations ?? [],
                        attachments = streamEvent.Attachments ?? [],
                        sessionState = streamEvent.SessionState,
                        messageKind = streamEvent.MessageKind,
                        output = streamEvent.Output,
                        question = streamEvent.Question,
                        // Phase 19: the connector calls the session now waits for (the chat shows the approval card).
                        approvals = streamEvent.Approvals
                    },
                    AgentChatStreamEventType.Reasoning => new
                    {
                        runId = streamEvent.RunId,
                        stepId = streamEvent.StepId,
                        text = streamEvent.Text
                    },
                    AgentChatStreamEventType.ToolCallStarted => new
                    {
                        runId = streamEvent.RunId,
                        stepId = streamEvent.StepId,
                        name = streamEvent.FunctionName,
                        label = AgentChatStreamEventNames.OntologyLabel,
                        inputSummary = streamEvent.InputSummary
                    },
                    AgentChatStreamEventType.ToolCallCompleted => new
                    {
                        runId = streamEvent.RunId,
                        stepId = streamEvent.StepId,
                        name = streamEvent.FunctionName,
                        status = streamEvent.StepStatus?.ToString(),
                        inputSummary = streamEvent.InputSummary,
                        durationMs = streamEvent.DurationMs,
                        errorCode = streamEvent.ErrorCode
                    },
                    AgentChatStreamEventType.ActionProposed => new
                    {
                        runId = streamEvent.RunId,
                        proposal = streamEvent.ActionProposal
                    },
                    _ => throw new InvalidOperationException("Unknown chat stream event.")
                };

                await WriteSseEventAsync(eventName, payload, cancellationToken);
                nextEvent = events.MoveNextAsync().AsTask();
            }

            await Response.WriteAsync("data: [DONE]\n\n", cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "Operation {Operation} failed. AgentId={AgentId}, TraceId={TraceId}, ErrorType={ErrorType}",
                "StreamAgentChat",
                agentId,
                correlationId,
                exception.GetType().Name);
            await WriteSseEventAsync(
                AgentChatStreamEventNames.Error,
                exception is AgentReplyFailedException { ErrorCode: AgentRunErrorCodes.CodeRunFailed }
                    ? new
                    {
                        message = "The code run failed or was cut off. Try again, or ask for a smaller step.",
                        code = (string?)AgentRunErrorCodes.CodeRunFailed,
                        correlationId
                    }
                    : exception is AgentReplyFailedException { ErrorCode: AgentRunErrorCodes.ModelBusy }
                    ? new
                    {
                        message = "The model is busy right now (its rate limit was reached). Try again in a minute.",
                        code = (string?)AgentRunErrorCodes.ModelBusy,
                        correlationId
                    }
                    : new
                    {
                        message = "The assistant response could not be completed.",
                        code = (string?)null,
                        correlationId
                    },
                CancellationToken.None);
            await Response.Body.FlushAsync(CancellationToken.None);
        }
        finally
        {
            await DisposeStreamAsync(events, nextEvent);
        }

        return new EmptyResult();
    }

    // An async iterator cannot be disposed while MoveNextAsync is pending (it throws NotSupportedException, which
    // would hide the original cancellation). The pending step shares the request token, so it ends on disconnect.
    private static async Task DisposeStreamAsync(IAsyncEnumerator<AgentChatStreamEvent> events, Task<bool>? pending)
    {
        if (pending is { IsCompleted: false })
        {
            try
            {
                await pending;
            }
            catch (Exception)
            {
                // The response has already failed or been cancelled; the step's own outcome is recorded by its run.
            }
        }
        await events.DisposeAsync();
    }

    // camelCase like the JSON API, with enums as names (for example a proposal's "Pending" status).
    private static readonly JsonSerializerOptions SseJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new global::System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private async Task WriteSseEventAsync(
        string eventName,
        object payload,
        CancellationToken cancellationToken)
    {
        await Response.WriteAsync($"event: {eventName}\n", cancellationToken);
        await Response.WriteAsync(
            $"data: {JsonSerializer.Serialize(payload, SseJson)}\n\n",
            cancellationToken);
        await Response.Body.FlushAsync(cancellationToken);
    }

    [HttpGet(ApiRoutes.AgentChatAvailable)]
    [Authorize(policy: Permissions.Agent.Chat)]
    public async Task<ActionResult<IReadOnlyList<AgentListItemResponse>>> ListChatAvailable(
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
        {
            return this.ToErrorResult<IReadOnlyList<AgentListItemResponse>>(scopeError!);
        }

        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
        {
            return this.ToErrorResult<IReadOnlyList<AgentListItemResponse>>(AgentErrors.TenantMembershipRequired);
        }

        var result = await chatQueryService.ListAvailableAsync(tenantId, cancellationToken);
        return result.IsSuccess
            ? Ok(await agentAccess.FilterChattableAsync(tenantId, userId, result.Value!, cancellationToken))
            : this.ToErrorResult<IReadOnlyList<AgentListItemResponse>>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentPublish)]
    [Authorize(policy: Permissions.Agent.Publish)]
    public async Task<ActionResult<AgentResponse>> Publish(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
        {
            return this.ToErrorResult<AgentResponse>(scopeError!);
        }

        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
        {
            return this.ToErrorResult<AgentResponse>(AgentErrors.TenantMembershipRequired);
        }

        if (await agentAccess.AuthorizeAsync(tenantId, userId, id, AgentAccessRequirement.Publish, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<AgentResponse>(accessError);
        var result = await commandService.PublishAsync(
            new PublishAgentCommand(id, tenantId, userId), cancellationToken);
        return result.IsSuccess
            ? Ok(await agentAccess.DescribeAsync(tenantId, userId, result.Value!, cancellationToken))
            : this.ToErrorResult<AgentResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentArchive)]
    [Authorize(policy: Permissions.Agent.Archive)]
    public async Task<IActionResult> Archive(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
        {
            return this.ToErrorResult(scopeError!);
        }

        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
        {
            return this.ToErrorResult(AgentErrors.TenantMembershipRequired);
        }

        if (await agentAccess.AuthorizeAsync(tenantId, userId, id, AgentAccessRequirement.Archive, cancellationToken)
            is { } accessError)
            return this.ToErrorResult(accessError);
        var result = await commandService.ArchiveAsync(
            new ArchiveAgentCommand(id, tenantId), cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentRestore)]
    [Authorize(Policy = Permissions.Agent.Restore)]
    [EndpointSummary("Restore an archived agent to Ready without publishing it")]
    [EndpointDescription("Requires Agent.Restore and active tenant membership. Restoration is blocked after irreversible resource deletion has started.")]
    [ProducesResponseType(typeof(AgentResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AgentResponse>> Restore(Guid id, CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
            return this.ToErrorResult<AgentResponse>(scopeError!);
        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return this.ToErrorResult<AgentResponse>(AgentErrors.TenantMembershipRequired);
        if (await agentAccess.AuthorizeAsync(tenantId, userId, id, AgentAccessRequirement.Restore, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<AgentResponse>(accessError);
        var result = await commandService.RestoreAsync(id, tenantId, cancellationToken);
        return result.IsSuccess ? Ok(await agentAccess.DescribeAsync(tenantId, userId, result.Value!, cancellationToken)) : this.ToErrorResult<AgentResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.AgentById)]
    [Authorize(policy: Permissions.Agent.Delete)]
    [EndpointSummary("Delete an unused agent; retained chat and usage history block deletion")]
    public async Task<IActionResult> Delete(
        [FromRoute] Guid id,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
        {
            return this.ToErrorResult(scopeError!);
        }

        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
        {
            return this.ToErrorResult(AgentErrors.TenantMembershipRequired);
        }

        if (await agentAccess.AuthorizeAsync(tenantId, userId, id, AgentAccessRequirement.Delete, cancellationToken)
            is { } accessError)
            return this.ToErrorResult(accessError);
        var result = await deletionService.DeleteAsync(tenantId, id, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentKnowledgeFiles)]
    [Authorize(policy: Permissions.Agent.ManageKnowledge)]
    [Consumes("multipart/form-data")]
    public async Task<ActionResult<AgentKnowledgeFileUploadResponse>> UploadKnowledgeFile(
        [FromRoute] Guid agentId,
        [FromForm] UploadAgentKnowledgeFileRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
        {
            return this.ToErrorResult<AgentKnowledgeFileUploadResponse>(scopeError!);
        }

        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
        {
            return this.ToErrorResult<AgentKnowledgeFileUploadResponse>(AgentErrors.TenantMembershipRequired);
        }

        if (await agentAccess.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.ManageKnowledge, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<AgentKnowledgeFileUploadResponse>(accessError);

        var file = request.File!;
        using var content = file.OpenReadStream();
        var result = await knowledgeFileCommandService.UploadAsync(
            new UploadAgentKnowledgeFileCommand(
                tenantId,
                agentId,
                userId,
                file.FileName,
                file.ContentType,
                file.Length,
                content,
                request.ChecksumSha256),
            cancellationToken);

        return result.IsSuccess
            ? Accepted(result.Value)
            : this.ToErrorResult<AgentKnowledgeFileUploadResponse>(result.Error!);
    }

    [HttpPost(ApiRoutes.AgentKnowledgeFromChatAttachment)]
    [Authorize(policy: Permissions.Agent.ManageKnowledge)]
    [EndpointSummary("Add a file attached in your chat with this agent to the agent's knowledge, without copying it")]
    public async Task<ActionResult<AgentKnowledgeFileUploadResponse>> PromoteChatAttachment(
        [FromRoute] Guid agentId,
        [FromRoute] Guid attachmentId,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
            return this.ToErrorResult<AgentKnowledgeFileUploadResponse>(scopeError!);
        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return this.ToErrorResult<AgentKnowledgeFileUploadResponse>(AgentErrors.TenantMembershipRequired);
        if (await agentAccess.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.ManageKnowledge, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<AgentKnowledgeFileUploadResponse>(accessError);
        var result = await knowledgeFileCommandService.PromoteChatAttachmentAsync(
            new PromoteChatAttachmentCommand(tenantId, userId, agentId, attachmentId), cancellationToken);
        return result.IsSuccess
            ? Accepted(result.Value)
            : this.ToErrorResult<AgentKnowledgeFileUploadResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.AgentKnowledgeFile)]
    [Authorize(policy: Permissions.Agent.ManageKnowledge)]
    [EndpointSummary("Remove a file from the agent's knowledge")]
    public async Task<IActionResult> DeleteKnowledgeFile(
        [FromRoute] Guid agentId,
        [FromRoute] Guid knowledgeFileId,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
            return this.ToErrorResult(scopeError!);
        if (await agentAccess.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.ManageKnowledge, cancellationToken)
            is { } accessError)
            return this.ToErrorResult(accessError);
        var result = await knowledgeFileDeletionService.DeleteAsync(
            new DeleteAgentKnowledgeFileCommand(tenantId, userId, agentId, knowledgeFileId), cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpGet(ApiRoutes.AgentKnowledgeFiles)]
    [Authorize(policy: Permissions.Agent.ManageKnowledge)]
    public async Task<ActionResult<IReadOnlyList<AgentKnowledgeFileResponse>>> ListKnowledgeFiles(
        [FromRoute] Guid agentId,
        CancellationToken cancellationToken)
    {
        if (!TryGetScope(out var tenantId, out var userId, out var scopeError))
        {
            return this.ToErrorResult<IReadOnlyList<AgentKnowledgeFileResponse>>(scopeError!);
        }

        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken))
        {
            return this.ToErrorResult<IReadOnlyList<AgentKnowledgeFileResponse>>(AgentErrors.TenantMembershipRequired);
        }

        if (await agentAccess.AuthorizeAsync(tenantId, userId, agentId, AgentAccessRequirement.ManageKnowledge, cancellationToken)
            is { } accessError)
            return this.ToErrorResult<IReadOnlyList<AgentKnowledgeFileResponse>>(accessError);
        var result = await knowledgeFileQueryService.ListAsync(agentId, tenantId, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<IReadOnlyList<AgentKnowledgeFileResponse>>(result.Error!);
    }

    private bool TryGetScope(
        out Guid tenantId,
        out Guid userId,
        out Lumora.Core.Application.Common.AppError? error)
    {
        tenantId = currentTenant.TenantId ?? Guid.Empty;
        userId = currentUser.UserId ?? Guid.Empty;
        error = null;

        if (tenantId == Guid.Empty)
        {
            error = AgentErrors.TenantContextRequired;
            return false;
        }

        if (userId == Guid.Empty)
        {
            error = AgentErrors.UserContextRequired;
            return false;
        }

        return true;
    }
}