using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using Lumora.Core.Api.Features.Agents.Controllers;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class AgentChatHttpTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid AgentId = Guid.NewGuid();
    private static readonly Guid SessionId = Guid.NewGuid();
    private static readonly Guid MessageId = Guid.NewGuid();
    private static readonly Guid ModelId = Guid.NewGuid();
    private static readonly Guid AttachmentId = Guid.NewGuid();

    [Theory]
    [InlineData(false, false, HttpStatusCode.Unauthorized)]
    [InlineData(true, false, HttpStatusCode.Forbidden)]
    public async Task Streaming_requires_authentication_and_chat_permission(bool authenticated, bool permission, HttpStatusCode status)
    {
        using var server = await Server(true);
        using var client = server.GetTestClient();
        if (authenticated) client.DefaultRequestHeaders.Add("Test-Identity", permission ? "allowed" : "denied");
        var response = await client.PostAsJsonAsync($"/api/agents/{AgentId}/chat/stream", new { sessionId = (Guid?)null, message = "hello" });
        Assert.Equal(status, response.StatusCode);
        Assert.DoesNotContain("text/event-stream", response.Content.Headers.ContentType?.MediaType ?? "");
    }

    [Fact]
    public async Task Membership_is_checked_before_streaming_or_issuing_upload_capabilities()
    {
        using var server = await Server(false);
        using var client = server.GetTestClient();
        client.DefaultRequestHeaders.Add("Test-Identity", "allowed");
        foreach (var path in new[] { "stream", "attachments" })
        {
            var response = await client.PostAsJsonAsync($"/api/agents/{AgentId}/chat/{path}",
                new { message = "hello", fileName = "test.pdf", contentType = "application/pdf", sizeBytes = 5 });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task Sse_frames_are_incremental_and_forward_model_and_attachment_ids()
    {
        SendAgentChatMessageCommand? command = null;
        using var gate = new CancellationTokenSource();
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var streamDrained = false;
        using var server = await Server(true, value => command = value, Events);
        using var client = server.GetTestClient();
        client.DefaultRequestHeaders.Add("Test-Identity", "allowed");
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/agents/{AgentId}/chat/stream")
        {
            Content = JsonContent.Create(new { sessionId = (Guid?)null, message = "hello", aiModelDeploymentId = ModelId, attachmentIds = new[] { AttachmentId } })
        };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);
        Assert.Contains("no-transform", response.Headers.CacheControl!.ToString());
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        Assert.Equal("event: start", await reader.ReadLineAsync());
        Assert.Contains(SessionId.ToString(), await reader.ReadLineAsync());
        Assert.Equal("", await reader.ReadLineAsync());
        Assert.Equal("event: delta", await reader.ReadLineAsync());
        Assert.Equal("data: {\"text\":\"First\"}", await reader.ReadLineAsync());
        Assert.Equal("", await reader.ReadLineAsync());
        Assert.False(released.Task.IsCompleted);
        Assert.Equal(ModelId, command!.AiModelDeploymentId);
        Assert.Equal(AttachmentId, Assert.Single(command.AttachmentIds!));
        released.SetResult();
        var remaining = await reader.ReadToEndAsync();
        Assert.Contains("event: complete\n", remaining);
        Assert.Contains("data: [DONE]\n\n", remaining);
        Assert.True(streamDrained);

        async IAsyncEnumerable<AgentChatStreamEvent> Events()
        {
            yield return new(AgentChatStreamEventType.Started, SessionId: SessionId);
            yield return new(AgentChatStreamEventType.Delta, Text: "First");
            await released.Task.WaitAsync(TimeSpan.FromSeconds(10), gate.Token);
            yield return new(AgentChatStreamEventType.Completed, AssistantMessageId: MessageId, CreatedAt: DateTime.UtcNow);
            streamDrained = true;
        }
    }

    [Fact]
    public async Task A_client_disconnect_during_a_slow_step_ends_the_stream_without_an_error()
    {
        var logs = new RecordingLoggerProvider();
        var stepStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stepCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = await Server(true, events: () => Events(), logs: logs);
        using var client = server.GetTestClient();
        client.DefaultRequestHeaders.Add("Test-Identity", "allowed");
        using var abort = new CancellationTokenSource();
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/agents/{AgentId}/chat/stream")
        {
            Content = JsonContent.Create(new { sessionId = (Guid?)null, message = "hello" })
        };
        using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, abort.Token))
        {
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
            Assert.Equal("event: start", await reader.ReadLineAsync());
            // Disconnect only once the server is inside the slow step. Cancelling right after the first frame can
            // dispose the iterator before it reaches the step, and then the step never sees the cancellation.
            await stepStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            abort.Cancel();
        }

        // The pending step observes the request token; the iterator is disposed only after it, so the
        // cancellation is not replaced by NotSupportedException and logged as a failure.
        await stepCancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(200);
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error && entry.Message.Contains("StreamAgentChat"));

        async IAsyncEnumerable<AgentChatStreamEvent> Events([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new(AgentChatStreamEventType.Started, SessionId: SessionId);
            try
            {
                stepStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            finally
            {
                stepCancelled.TrySetResult();
            }
            yield return new(AgentChatStreamEventType.Completed, AssistantMessageId: MessageId, CreatedAt: DateTime.UtcNow);
        }
    }

    [Fact]
    public async Task Action_proposals_stream_as_their_own_event_with_string_enums()
    {
        var proposal = new Lumora.Core.Application.Features.Ontology.Actions.ActionProposalResponse(Guid.NewGuid(), Guid.NewGuid(),
            "submitEstimate", "Submit estimate", "Submit estimate: P-301", OntologyActionConfirmation.UserConfirms,
            OntologyActionProposalStatus.Pending, System.Text.Json.JsonDocument.Parse("""{"project":"P-301"}""").RootElement, UserId, null,
            AgentId, null, SessionId, null, null, null, null, null, DateTime.UtcNow.AddHours(24), DateTime.UtcNow, true, true);
        using var server = await Server(true, events: Events);
        using var client = server.GetTestClient();
        client.DefaultRequestHeaders.Add("Test-Identity", "allowed");

        var response = await client.PostAsJsonAsync($"/api/agents/{AgentId}/chat/stream", new { sessionId = (Guid?)null, message = "submit it" });
        var frames = ParseFrames(await response.Content.ReadAsStringAsync());

        var frame = frames.Single(item => item.Event == "action.proposed").Data;
        var sent = frame.GetProperty("proposal");
        Assert.Equal(("Pending", "UserConfirms", "P-301"), (sent.GetProperty("status").GetString(), sent.GetProperty("confirmation").GetString(),
            sent.GetProperty("parameters").GetProperty("project").GetString()));
        Assert.True(sent.GetProperty("canConfirm").GetBoolean());

        async IAsyncEnumerable<AgentChatStreamEvent> Events()
        {
            await Task.CompletedTask;
            yield return new(AgentChatStreamEventType.Started, SessionId: SessionId);
            yield return new(AgentChatStreamEventType.ActionProposed, RunId: Guid.NewGuid(), ActionProposal: proposal);
            yield return new(AgentChatStreamEventType.Delta, Text: "Proposed.");
            yield return new(AgentChatStreamEventType.Completed, AssistantMessageId: MessageId, CreatedAt: DateTime.UtcNow);
        }
    }

    [Fact]
    public async Task A_completion_that_waits_for_approval_carries_the_calls()
    {
        // Phase 19: a resumed turn can pause again for another call; the client shows the card from this event.
        using var server = await Server(true, events: Events);
        using var client = server.GetTestClient();
        client.DefaultRequestHeaders.Add("Test-Identity", "allowed");

        var response = await client.PostAsJsonAsync($"/api/agents/{AgentId}/chat/stream", new { sessionId = (Guid?)null, message = "search the docs" });
        var frames = ParseFrames(await response.Content.ReadAsStringAsync());

        var completed = frames.Single(item => item.Event == "complete").Data;
        Assert.Equal("WaitingForInput", completed.GetProperty("sessionState").GetString());
        var approval = Assert.Single(completed.GetProperty("approvals").EnumerateArray().ToArray());
        Assert.Equal(("mcpr_1", "docs", "fetch", """{"url":"https://example.com"}"""), (approval.GetProperty("id").GetString(),
            approval.GetProperty("serverLabel").GetString(), approval.GetProperty("toolName").GetString(), approval.GetProperty("arguments").GetString()));

        async IAsyncEnumerable<AgentChatStreamEvent> Events()
        {
            await Task.CompletedTask;
            yield return new(AgentChatStreamEventType.Started, SessionId: SessionId);
            yield return new(AgentChatStreamEventType.Completed, AssistantMessageId: MessageId, CreatedAt: DateTime.UtcNow,
                SessionState: AgentSessionState.WaitingForInput, MessageKind: AgentChatMessageKind.Approval,
                Approvals: [new("mcpr_1", "docs", "fetch", """{"url":"https://example.com"}""")]);
        }
    }

    [Fact]
    public async Task Promoting_a_chat_attachment_needs_the_manage_knowledge_permission()
    {
        using var server = await Server(true);
        using var client = server.GetTestClient();
        var route = $"/api/agents/{AgentId}/knowledge-files/from-chat-attachments/{AttachmentId}";

        client.DefaultRequestHeaders.Add("Test-Identity", "allowed");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(route, null)).StatusCode);
        client.DefaultRequestHeaders.Remove("Test-Identity");
        client.DefaultRequestHeaders.Add("Test-Identity", "knowledge");
        var accepted = await client.PostAsync(route, null);

        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        using var body = System.Text.Json.JsonDocument.Parse(await accepted.Content.ReadAsStringAsync());
        Assert.Equal("QueuedForIngestion", body.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Removing_a_knowledge_file_needs_the_manage_knowledge_permission()
    {
        using var server = await Server(true);
        using var client = server.GetTestClient();

        client.DefaultRequestHeaders.Add("Test-Identity", "allowed");
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.DeleteAsync($"/api/agents/{AgentId}/knowledge-files/{AttachmentId}")).StatusCode);
        client.DefaultRequestHeaders.Remove("Test-Identity");
        client.DefaultRequestHeaders.Add("Test-Identity", "knowledge");

        Assert.Equal(HttpStatusCode.NoContent,
            (await client.DeleteAsync($"/api/agents/{AgentId}/knowledge-files/{AttachmentId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.DeleteAsync($"/api/agents/{AgentId}/knowledge-files/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Activity_events_use_documented_names_and_string_statuses()
    {
        var runId = Guid.NewGuid();
        var stepId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        using var server = await Server(true, events: Events);
        using var client = server.GetTestClient();
        client.DefaultRequestHeaders.Add("Test-Identity", "allowed");

        var response = await client.PostAsJsonAsync($"/api/agents/{AgentId}/chat/stream", new { sessionId = (Guid?)null, message = "hello" });
        var frames = ParseFrames(await response.Content.ReadAsStringAsync());

        Assert.Equal(["start", "reasoning", "tool_call.started", "tool_call.completed", "delta", "complete"],
            frames.Where(frame => frame.Event is not null).Select(frame => frame.Event));
        Assert.Equal(runId, frames[0].Data.GetProperty("runId").GetGuid());
        Assert.Equal("Checking", frames[1].Data.GetProperty("text").GetString());
        var started = frames[2].Data;
        Assert.Equal(stepId, started.GetProperty("stepId").GetGuid());
        Assert.Equal(stepId, frames[3].Data.GetProperty("stepId").GetGuid());
        Assert.Equal("knowledge.search", started.GetProperty("name").GetString());
        Assert.Equal("LumoraOntology", started.GetProperty("label").GetString());
        Assert.Equal("shot blasting", started.GetProperty("inputSummary").GetString());
        var completed = frames[3].Data;
        Assert.Equal("Succeeded", completed.GetProperty("status").GetString());
        Assert.Equal(1200, completed.GetProperty("durationMs").GetInt64());
        var citation = Assert.Single(frames[5].Data.GetProperty("citations").EnumerateArray());
        Assert.Equal("S1", citation.GetProperty("marker").GetString());
        Assert.Equal(fileId, citation.GetProperty("knowledgeFileId").GetGuid());
        Assert.Equal(850, frames[5].Data.GetProperty("thinkingMs").GetInt32());

        async IAsyncEnumerable<AgentChatStreamEvent> Events()
        {
            await Task.Yield();
            yield return new(AgentChatStreamEventType.Started, SessionId: SessionId, RunId: runId);
            yield return new(AgentChatStreamEventType.Reasoning, Text: "Checking", RunId: runId, StepId: Guid.NewGuid());
            yield return new(AgentChatStreamEventType.ToolCallStarted, RunId: runId, StepId: stepId,
                FunctionName: "knowledge.search", InputSummary: "shot blasting");
            yield return new(AgentChatStreamEventType.ToolCallCompleted, RunId: runId, StepId: stepId,
                FunctionName: "knowledge.search", StepStatus: AgentRunStepStatus.Succeeded, DurationMs: 1200);
            yield return new(AgentChatStreamEventType.Delta, Text: "Answer [S1]");
            yield return new(AgentChatStreamEventType.Completed, AssistantMessageId: MessageId, CreatedAt: DateTime.UtcNow,
                RunId: runId, ThinkingMs: 850, Citations: [new("S1", fileId, "report.pdf", "quote")]);
        }
    }

    [Theory]
    [InlineData(null, true, HttpStatusCode.Unauthorized)]
    [InlineData("denied", true, HttpStatusCode.Forbidden)]
    [InlineData("allowed", false, HttpStatusCode.Forbidden)]
    public async Task Run_detail_requires_authentication_permission_and_membership(string? identity, bool member, HttpStatusCode status)
    {
        var queried = false;
        using var server = await Server(member, query: (_, _) => { queried = true; return null; });
        using var client = server.GetTestClient();
        if (identity is not null) client.DefaultRequestHeaders.Add("Test-Identity", identity);

        var response = await client.GetAsync($"/api/agents/{AgentId}/chat/sessions/{SessionId}/runs/{Guid.NewGuid()}");

        Assert.Equal(status, response.StatusCode);
        Assert.False(queried);
    }

    [Fact]
    public async Task Run_detail_is_not_found_when_the_owner_scoped_query_finds_nothing()
    {
        using var server = await Server(true, query: (method, _) => method.Name == "GetRunAsync"
            ? Task.FromResult(Result<AgentChatRunResponse>.Failure(AgentChatErrors.RunNotFound))
            : throw new NotSupportedException(method.Name));
        using var client = server.GetTestClient();
        client.DefaultRequestHeaders.Add("Test-Identity", "allowed");

        var response = await client.GetAsync($"/api/agents/{AgentId}/chat/sessions/{SessionId}/runs/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Run_detail_returns_the_owners_trace_with_string_enums()
    {
        var runId = Guid.NewGuid();
        object?[]? arguments = null;
        using var server = await Server(true, query: (method, args) =>
        {
            if (method.Name != "GetRunAsync") throw new NotSupportedException(method.Name);
            arguments = args;
            return Task.FromResult(Result<AgentChatRunResponse>.Success(new(
                runId, AgentRunStatus.Completed, "POLICY_V1", 2, 42, 12, null, DateTime.UtcNow, DateTime.UtcNow, 900,
                [new(Guid.NewGuid(), 1, AgentRunStepKind.ToolCall, "knowledge.search", "shot blasting",
                    AgentRunStepStatus.Succeeded, "{\"query\":\"shot blasting\"}", "[]", null, DateTime.UtcNow, DateTime.UtcNow, 1200)],
                [])));
        });
        using var client = server.GetTestClient();
        client.DefaultRequestHeaders.Add("Test-Identity", "allowed");

        var response = await client.GetAsync($"/api/agents/{AgentId}/chat/sessions/{SessionId}/runs/{runId}");
        var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([TenantId, UserId, AgentId, SessionId, runId], arguments!.Take(5).Cast<Guid>());
        Assert.Equal("Completed", body.GetProperty("status").GetString());
        var step = Assert.Single(body.GetProperty("steps").EnumerateArray());
        Assert.Equal("ToolCall", step.GetProperty("kind").GetString());
        Assert.Equal("Succeeded", step.GetProperty("status").GetString());
    }

    private sealed record SseFrame(string? Event, System.Text.Json.JsonElement Data);

    private static List<SseFrame> ParseFrames(string body)
    {
        var frames = new List<SseFrame>();
        foreach (var block in body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string? name = null;
            string? data = null;
            foreach (var line in block.Split('\n'))
            {
                if (line.StartsWith("event: ", StringComparison.Ordinal)) name = line["event: ".Length..];
                if (line.StartsWith("data: ", StringComparison.Ordinal)) data = line["data: ".Length..];
            }
            if (data is null || data == "[DONE]") continue;
            frames.Add(new(name, System.Text.Json.JsonDocument.Parse(data).RootElement.Clone()));
        }
        return frames;
    }

    private static Task<IHost> Server(bool member, Action<SendAgentChatMessageCommand>? capture = null,
        Func<IAsyncEnumerable<AgentChatStreamEvent>>? events = null,
        Func<MethodInfo, object?[]?, object?>? query = null, ILoggerProvider? logs = null) =>
        new HostBuilder().ConfigureWebHost(web => web.UseTestServer().ConfigureServices(services =>
        {
            services.AddLogging(builder =>
            {
                if (logs is not null) builder.AddProvider(logs);
            });
            services.AddControllers().AddApplicationPart(typeof(AgentsController).Assembly)
                .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
            services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuth>("Test", _ => { });
            services.AddAuthorization(options =>
            {
                options.AddPolicy(Permissions.Agent.Chat, policy => policy.RequireClaim("permission", Permissions.Agent.Chat));
                options.AddPolicy(Permissions.Agent.ManageKnowledge, policy => policy.RequireClaim("permission", Permissions.Agent.ManageKnowledge));
            });
            services.AddSingleton(Stub<ICurrentUser>((method, _) => method.Name == "get_UserId" ? UserId : true));
            services.AddSingleton(Stub<ICurrentTenantService>((_, _) => TenantId));
            services.AddSingleton(Stub<ITenantMembershipService>((_, _) => Task.FromResult(member)));
            services.AddSingleton(Stub<IAgentChatCommandService>((method, args) =>
            {
                if (method.Name != "StreamMessageAsync") throw new NotSupportedException(method.Name);
                capture?.Invoke((SendAgentChatMessageCommand)args![0]!);
                return Task.FromResult(Result<IAsyncEnumerable<AgentChatStreamEvent>>.Success(events!()));
            }));
            services.AddSingleton(Stub<IAgentCommandService>());
            services.AddSingleton(Stub<IAgentDeletionService>());
            services.AddSingleton(Stub<Lumora.Core.Application.Features.Agents.Sessions.IAgentSessionPreviewService>());
            services.AddSingleton(Stub<IAgentQueryService>());
            services.AddSingleton(Stub<IAgentKnowledgeFileCommandService>((method, args) =>
            {
                if (method.Name != nameof(IAgentKnowledgeFileCommandService.PromoteChatAttachmentAsync)) throw new NotSupportedException(method.Name);
                var command = (PromoteChatAttachmentCommand)args![0]!;
                return Task.FromResult(Result<AgentKnowledgeFileUploadResponse>.Success(
                    new(command.AgentId, command.AttachmentId, Guid.NewGuid(), "notes.txt", KnowledgeFileStatus.QueuedForIngestion)));
            }));
            services.AddSingleton(Stub<IAgentKnowledgeFileQueryService>());
            services.AddSingleton(Stub<IAgentKnowledgeFileDeletionService>((method, args) =>
            {
                var command = (DeleteAgentKnowledgeFileCommand)args![0]!;
                return Task.FromResult(command.KnowledgeFileId == AttachmentId
                    ? Result.Success()
                    : Result.Failure(AgentKnowledgeFileErrors.KnowledgeFileNotFound));
            }));
            services.AddSingleton(Stub<IAgentProviderBindingCommandService>());
            services.AddSingleton(Stub<IAgentChatQueryService>(query));
            services.AddSingleton(Stub<IAgentChatSessionService>());
            services.AddSingleton(Stub<IAgentChatAttachmentService>());
            services.AddSingleton(Stub<IAgentAccessService>((method, _) => method.Name == "AuthorizeAsync"
                ? Task.FromResult<AppError?>(null)
                : throw new NotSupportedException(method.Name)));
        }).Configure(app =>
        {
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseEndpoints(endpoints => endpoints.MapControllers());
        })).StartAsync();

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?>? invoke = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, TestProxy>();
        ((TestProxy)(object)proxy).InvokeMethod = invoke;
        return proxy;
    }

    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
        }

        private sealed class Logger(RecordingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                owner.Entries.Enqueue((logLevel, formatter(state, exception)));
        }
    }

    public class TestProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?>? InvokeMethod { get; set; }
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            InvokeMethod?.Invoke(method!, args) ?? throw new NotSupportedException(method?.Name);
    }

    private sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("Test-Identity", out var identity))
                return Task.FromResult(AuthenticateResult.NoResult());
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, UserId.ToString()) };
            if (identity == "allowed") claims.Add(new("permission", Permissions.Agent.Chat));
            if (identity == "knowledge") claims.Add(new("permission", Permissions.Agent.ManageKnowledge));
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
