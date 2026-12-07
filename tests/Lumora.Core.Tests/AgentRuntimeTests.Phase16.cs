using System.Text.Json;
using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.AI.Platform.Abstractions.Tools;
using Lumora.AI.Platform.Testing;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Sessions;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Features.Agents.Repositories;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lumora.Core.Tests;

// Phase 16, P2-P4: pausing for the person's answer, typed output, continuing after a proposal decision, agent versions,
// the session log and the sessions view.
public sealed partial class AgentRuntimeTests
{
    private static void Select(RuntimeFixture runtime, string function) => runtime.Agent.OntologyFunctions.Add(new AgentOntologyFunctionEntity
    { TenantId = runtime.Agent.TenantId, AgentId = runtime.Agent.Id, FunctionApiName = function });

    private static async Task<List<AgentChatStreamEvent>> Collect(RuntimeFixture runtime, SendAgentChatMessageCommand command)
    {
        var result = await runtime.Command.StreamMessageAsync(command, default);
        Assert.True(result.IsSuccess, result.Error?.Message);
        var events = new List<AgentChatStreamEvent>();
        await foreach (var item in result.Value!) events.Add(item);
        return events;
    }

    private static async Task<string[]> EventTypesAsync(RuntimeFixture runtime, Guid sessionId) =>
        (await new AgentSessionEventRepository(runtime.Db).ListAsync(runtime.Agent.TenantId, sessionId, 100, default))
            .Select(item => item.Type).ToArray();

    [Fact]
    public async Task A_clarification_pauses_the_session_and_the_answer_resumes_the_same_model_turn()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false,
            ScriptedChatRuntime.ToolCallTurn(Conversation, [new AiToolCall("call_1", "clarification_request",
                JsonSerializer.Serialize(new { intro = "I need two details.", questions = new object[] {
                    new { id = "office", question = "Which office?", type = "choice", options = new[] { "Tokyo", "Osaka" }, allowOther = true },
                    new { id = "from", question = "From which date?", type = "date", options = new[] { "ignored" } } } }))], 20, 4),
            ScriptedChatRuntime.TextTurn(Conversation, "Tokyo has 3 open estimates.", 30, 6));
        Select(runtime, OntologyFunctionApiNames.ClarificationRequest);
        await runtime.Db.SaveChangesAsync();

        var first = await Collect(runtime, runtime.Send());
        Assert.Contains(runtime.Provider.Requests[0].Tools!, tool => tool.Name == "clarification_request");
        Assert.Equal("I need two details.\n\n1. Which office? (Tokyo / Osaka)\n2. From which date?",
            first.Single(item => item.Type == AgentChatStreamEventType.Delta).Text);
        var completed = first.Single(item => item.Type == AgentChatStreamEventType.Completed);
        Assert.Equal((AgentSessionState.WaitingForInput, AgentChatMessageKind.Clarification), (completed.SessionState, completed.MessageKind));
        // A reply that is only a form still reports how long the agent thought, so the chat never shows "Thinking…" after it.
        Assert.NotNull(completed.ThinkingMs);
        // The form travels as data for the chat: typed fields, options only on choice fields.
        var office = completed.Question!.Questions[0];
        Assert.Equal(("choice", true, true), (office.Type, office.AllowOther, office.Required));
        Assert.Equal(["Tokyo", "Osaka"], office.Options);
        Assert.Equal(("date", null), (completed.Question.Questions[1].Type, completed.Question.Questions[1].Options));
        var waiting = Lumora.Core.Application.Features.Agents.Services.AgentChatQueryService.SessionResponse(
            await runtime.Db.AgentChatSession.AsNoTracking().SingleAsync(), "t");
        Assert.Equal(("I need two details.", 2, "date"),
            (waiting.PendingQuestion!.Question, waiting.PendingQuestion.Questions.Count, waiting.PendingQuestion.Questions[1].Type));
        var sessionId = first[0].SessionId!.Value;
        var session = await runtime.Db.AgentChatSession.AsNoTracking().SingleAsync();
        Assert.Equal("call_1", session.PendingCall!.RootElement.GetProperty("callId").GetString());
        Assert.Equal(AgentChatMessageKind.Clarification, (await runtime.Db.AgentChatMessage.AsNoTracking()
            .SingleAsync(item => item.Role == AgentChatMessageRole.Assistant)).Kind);

        // Files cannot ride along with an answer: the provider awaits only the call's result.
        Assert.Equal(AgentChatErrors.AnswerWithoutFiles, (await runtime.Command.StreamMessageAsync(
            runtime.Send() with { SessionId = sessionId, AttachmentIds = [Guid.NewGuid()] }, default)).Error);

        var second = await Collect(runtime, runtime.Send() with
        {
            SessionId = sessionId,
            Message = "Which office? Tokyo",
            Answers = new Dictionary<string, string> { ["office"] = "Tokyo", ["from"] = "2026-11-20" }
        });
        var resumed = runtime.Provider.Requests[1];
        Assert.Equal("", resumed.Message);
        var answer = Assert.Single(resumed.ToolResults!);
        Assert.Equal(("call_1", "{\"answers\":{\"office\":\"Tokyo\",\"from\":\"2026-11-20\"}}"), (answer.CallId, answer.Content));
        Assert.Equal(AgentSessionState.Idle, second.Single(item => item.Type == AgentChatStreamEventType.Completed).SessionState);
        runtime.Db.ChangeTracker.Clear();
        Assert.Null((await runtime.Db.AgentChatSession.SingleAsync()).PendingCall);
        Assert.Equal([AgentSessionEventTypes.SessionStarted, AgentSessionEventTypes.UserMessage, AgentSessionEventTypes.ClarificationAsked,
            AgentSessionEventTypes.ClarificationAnswered, AgentSessionEventTypes.AssistantMessage], await EventTypesAsync(runtime, sessionId));
    }

    [Fact]
    public async Task An_agent_with_an_output_is_reminded_once_then_ends_the_session_with_its_typed_result()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false,
            ScriptedChatRuntime.TextTurn(Conversation, "The ticket looks urgent.", 20, 4),
            ScriptedChatRuntime.ToolCallTurn(Conversation, [new AiToolCall("call_1", "session_output",
                JsonSerializer.Serialize(new { priority = "high", reason = "Outage" }))], 20, 4));
        runtime.Agent.SessionSetup = AgentSessionSetupJson.Write(new(InitialMessage: "Triage the ticket.", Output:
        [
            new("priority", AgentOutputType.Enum, Values: ["low", "high"]),
            new("reason", Required: false)
        ]));
        await runtime.Db.SaveChangesAsync();

        var events = await Collect(runtime, runtime.Send());

        var tool = runtime.Provider.Requests[0].Tools!.Single(item => item.Name == "session_output");
        Assert.Contains("\"enum\":[\"low\",\"high\"]", tool.Schema);
        Assert.Contains("\"required\":[\"priority\"]", tool.Schema);
        Assert.Contains("session_output", runtime.Provider.Requests[1].Message);
        var completed = events.Single(item => item.Type == AgentChatStreamEventType.Completed);
        Assert.Equal(AgentSessionState.Completed, completed.SessionState);
        Assert.Equal("high", completed.Output!.Value.GetProperty("priority").GetString());
        runtime.Db.ChangeTracker.Clear();
        var session = await runtime.Db.AgentChatSession.SingleAsync();
        Assert.Equal("Outage", session.Output!.RootElement.GetProperty("reason").GetString());
        Assert.Equal(AgentChatErrors.SessionCompleted,
            (await runtime.Command.SendMessageAsync(runtime.Send() with { SessionId = session.Id }, default)).Error);
        Assert.Contains(AgentSessionEventTypes.OutputReturned, await EventTypesAsync(runtime, session.Id));
    }

    [Fact]
    public async Task A_decided_proposal_continues_the_session_with_its_outcome_as_an_event()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false,
            ScriptedChatRuntime.ToolCallTurn(Conversation, [new AiToolCall("call_1", "actions_propose", JsonSerializer.Serialize(new
            {
                actionType = "submitEstimate",
                parameters = new { project = "P-301" }
            }))], 20, 4),
            ScriptedChatRuntime.TextTurn(Conversation, "Please confirm the submission.", 40, 9),
            ScriptedChatRuntime.TextTurn(Conversation, "P-301 is submitted. Nothing else is left.", 40, 9));
        await PublishIndexedPackAsync(runtime);
        Select(runtime, OntologyFunctionApiNames.ActionsPropose);
        await runtime.Db.SaveChangesAsync();
        var events = await runtime.StreamAsync();
        var proposal = events.Single(item => item.Type == AgentChatStreamEventType.ActionProposed).ActionProposal!;
        var sessionId = events[0].SessionId!.Value;

        // Before a decision there is nothing to continue from.
        Assert.Equal(AgentChatErrors.ProposalNotDecided, (await runtime.Command.StreamMessageAsync(
            runtime.Send() with { SessionId = sessionId, Message = "", ContinueAfterProposalId = proposal.Id }, default)).Error);
        Assert.True((await OntologyTestServices.Actions(runtime.Db).ConfirmAsync(runtime.Agent.TenantId, runtime.UserId, proposal.Id, default)).IsSuccess);
        runtime.Db.ChangeTracker.Clear();

        await Collect(runtime, runtime.Send() with { SessionId = sessionId, Message = "", ContinueAfterProposalId = proposal.Id });

        Assert.StartsWith("[Event, not a message from the person] The proposal \"Submit estimate: P-301 · School gym\" is now Applied",
            runtime.Provider.Requests[^1].Message);
        var note = await runtime.Db.AgentChatMessage.AsNoTracking().Where(item => item.Kind == AgentChatMessageKind.Event).SingleAsync();
        Assert.Equal("Applied: Submit estimate: P-301 · School gym", note.Content);
        Assert.Contains(AgentSessionEventTypes.ProposalDecided, await EventTypesAsync(runtime, sessionId));
    }

    [Fact]
    public async Task New_sessions_pin_the_latest_published_version_and_editing_the_agent_does_not_change_them()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false,
            ScriptedChatRuntime.TextTurn(Conversation, "One.", 10, 2),
            ScriptedChatRuntime.TextTurn(Conversation, "Two.", 10, 2),
            ScriptedChatRuntime.TextTurn(Conversation, "Three.", 10, 2));
        var versions = new AgentVersionRepository(runtime.Db);
        Version(runtime, 1, "Version one policy.");
        await runtime.Db.SaveChangesAsync();

        await Collect(runtime, runtime.Send());
        Assert.StartsWith("Version one policy.", runtime.Provider.Requests[0].Instructions);
        var session = await runtime.Db.AgentChatSession.AsNoTracking().SingleAsync();

        runtime.Agent.Instructions = "Edited, unpublished policy.";
        Version(runtime, 2, "Version two policy.");
        await runtime.Db.SaveChangesAsync();
        runtime.Db.ChangeTracker.Clear();
        await Collect(runtime, runtime.Send() with { SessionId = session.Id });
        Assert.StartsWith("Version one policy.", runtime.Provider.Requests[1].Instructions);
        // The tracked agent itself was never changed by the version.
        Assert.Equal("Edited, unpublished policy.", (await runtime.Db.Agent.AsNoTracking().SingleAsync()).Instructions);

        var switched = await new AgentSessionVersionService(new AgentChatSessionRepository(runtime.Db), versions,
            new AgentSessionEventRepository(runtime.Db), new UnitOfWork(runtime.Db))
            .UseLatestVersionAsync(runtime.Agent.TenantId, runtime.UserId, runtime.Agent.Id, session.Id, default);
        Assert.Equal(2, switched.Value!.AgentVersionNumber);
        runtime.Db.ChangeTracker.Clear();
        await Collect(runtime, runtime.Send() with { SessionId = session.Id });
        Assert.StartsWith("Version two policy.", runtime.Provider.Requests[2].Instructions);
        Assert.Contains(AgentSessionEventTypes.VersionChanged, await EventTypesAsync(runtime, session.Id));
    }

    [Fact]
    public async Task Managers_see_automation_sessions_but_never_a_persons_chat()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false,
            ScriptedChatRuntime.TextTurn(Conversation, "Chat answer.", 10, 2),
            ScriptedChatRuntime.TextTurn(Conversation, "Automation answer.", 10, 2));
        await Collect(runtime, runtime.Send());
        await Collect(runtime, runtime.Send() with { Origin = AgentSessionOrigin.Automation });
        var views = new AgentSessionViewService(new AgentChatSessionRepository(runtime.Db), new AgentSessionEventRepository(runtime.Db));
        var chat = await runtime.Db.AgentChatSession.AsNoTracking().SingleAsync(item => item.Origin == AgentSessionOrigin.Chat);
        var automation = await runtime.Db.AgentChatSession.AsNoTracking().SingleAsync(item => item.Origin == AgentSessionOrigin.Automation);
        var manager = Guid.NewGuid();

        var listed = await views.ListForManagerAsync(runtime.Agent.TenantId, runtime.Agent.Id, default);
        Assert.Equal([automation.Id], listed.Value!.Select(item => item.Id));
        Assert.Equal(AgentChatErrors.SessionNotFound,
            (await views.GetTimelineAsync(runtime.Agent.TenantId, manager, runtime.Agent.Id, chat.Id, canManage: true, default)).Error);
        Assert.Equal(AgentChatErrors.SessionNotFound,
            (await views.GetTimelineAsync(runtime.Agent.TenantId, manager, runtime.Agent.Id, automation.Id, canManage: false, default)).Error);
        var timeline = await views.GetTimelineAsync(runtime.Agent.TenantId, manager, runtime.Agent.Id, automation.Id, canManage: true, default);
        Assert.Equal(["Automation answer."], timeline.Value!.Messages.Where(item => item.Role == AgentChatMessageRole.Assistant).Select(item => item.Content));
        Assert.Equal(AgentSessionEventTypes.SessionStarted, timeline.Value.Events[0].Type);
        // The owner always reads their own chat.
        Assert.True((await views.GetTimelineAsync(runtime.Agent.TenantId, runtime.UserId, runtime.Agent.Id, chat.Id, false, default)).IsSuccess);
    }

    [Fact]
    public async Task The_run_agent_effect_starts_an_automation_session_with_the_trigger_inputs()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false, ScriptedChatRuntime.TextTurn(Conversation, "Reviewed P-1.", 10, 2));
        runtime.Agent.SessionSetup = AgentSessionSetupJson.Write(new([new("project", "Project", Required: true)],
            InitialMessage: "Review the project."));
        await runtime.Db.SaveChangesAsync();
        var runner = new AgentAutomationRunner(new PrincipalAllowed(), new AgentRepository(runtime.Db), new AgentVersionRepository(runtime.Db),
            runtime.Command);

        var result = await runner.RunAsync(runtime.Agent.TenantId, runtime.UserId, runtime.Agent.Id,
            new Dictionary<string, JsonElement> { ["project"] = JsonSerializer.SerializeToElement("P-1") }, default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.EndsWith("answered.", result.Value);
        var session = await runtime.Db.AgentChatSession.AsNoTracking().SingleAsync();
        Assert.Equal((AgentSessionOrigin.Automation, "P-1"), (session.Origin, session.Inputs!.RootElement.GetProperty("project").GetString()));
        Assert.Equal("Review the project.", runtime.Provider.Requests[0].Message);

        var denied = new AgentAutomationRunner(new PrincipalAllowed(false), new AgentRepository(runtime.Db),
            new AgentVersionRepository(runtime.Db), runtime.Command);
        Assert.False((await denied.RunAsync(runtime.Agent.TenantId, runtime.UserId, runtime.Agent.Id, new Dictionary<string, JsonElement>(), default)).IsSuccess);
    }

    [Fact]
    public void A_form_answer_may_fill_every_field_the_agent_can_ask()
    {
        var validator = new Lumora.Core.Application.Features.Agents.Validators.SendAgentChatMessageCommandValidator();
        var full = Enumerable.Range(1, ClarificationQuestionTypes.MaxFields).ToDictionary(index => $"field{index}", index => "x");
        var command = new SendAgentChatMessageCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "x", Answers: full);
        Assert.True(validator.Validate(command).IsValid);
        Assert.False(validator.Validate(command with { Answers = new Dictionary<string, string>(full) { ["extra"] = "x" } }).IsValid);
    }

    [Fact]
    public async Task An_automation_event_continues_an_open_automation_session_but_never_a_persons_chat()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false,
            ScriptedChatRuntime.TextTurn(Conversation, "Chat answer.", 10, 2),
            ScriptedChatRuntime.TextTurn(Conversation, "Watching P-1.", 10, 2),
            ScriptedChatRuntime.TextTurn(Conversation, "P-1 is late; I flagged it.", 10, 2));
        await Collect(runtime, runtime.Send());
        await Collect(runtime, runtime.Send() with { Origin = AgentSessionOrigin.Automation });
        var automation = await runtime.Db.AgentChatSession.AsNoTracking().SingleAsync(item => item.Origin == AgentSessionOrigin.Automation);
        var chat = await runtime.Db.AgentChatSession.AsNoTracking().SingleAsync(item => item.Origin == AgentSessionOrigin.Chat);
        var runner = new AgentAutomationRunner(new PrincipalAllowed(), new AgentRepository(runtime.Db), new AgentVersionRepository(runtime.Db),
            runtime.Command, new AgentChatSessionRepository(runtime.Db));

        var sent = await runner.SendEventAsync(runtime.Agent.TenantId, runtime.UserId, runtime.Agent.Id, null, "Project P-1 is now late.", default);

        Assert.True(sent.IsSuccess, sent.Error?.Message);
        Assert.Contains(automation.Id.ToString(), sent.Value);
        Assert.StartsWith("[Event from an automation, not a message from the person] Project P-1 is now late.", runtime.Provider.Requests[^1].Message);
        var note = await runtime.Db.AgentChatMessage.AsNoTracking()
            .Where(item => item.SessionId == automation.Id && item.Role == AgentChatMessageRole.User).OrderBy(item => item.CreatedAt).LastAsync();
        Assert.Equal((AgentChatMessageKind.Event, "Event: Project P-1 is now late."), (note.Kind, note.Content));
        Assert.Contains(AgentSessionEventTypes.EventReceived, await EventTypesAsync(runtime, automation.Id));
        // A person's chat never takes an automation's event, even when named.
        Assert.Equal(AgentChatErrors.SessionNotFound,
            (await runner.SendEventAsync(runtime.Agent.TenantId, runtime.UserId, runtime.Agent.Id, chat.Id, "Ignored.", default)).Error);
        Assert.Equal(3, runtime.Provider.Requests.Count);
    }

    [Fact]
    public async Task Each_publish_freezes_a_numbered_version_of_the_agents_behavior()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false);
        var service = new Lumora.Core.Application.Features.Agents.Services.AgentCommandService(
            new AgentRepository(runtime.Db), new AiModelDeploymentRepository(runtime.Db), new UnitOfWork(runtime.Db),
            new Lumora.Core.Application.Features.Agents.Validators.CreateAgentCommandValidator(),
            new Lumora.Core.Application.Features.Agents.Validators.UpdateAgentCommandValidator(),
            new Lumora.Core.Application.Features.Agents.Validators.ArchiveAgentCommandValidator(),
            new Lumora.Core.Application.Features.Agents.Validators.PublishAgentCommandValidator(),
            OntologyTestServices.Scope(runtime.Db, runtime.UserId), versions: new AgentVersionRepository(runtime.Db));
        var publish = new Lumora.Core.Application.Features.Agents.Commands.PublishAgentCommand(runtime.Agent.Id, runtime.Agent.TenantId, runtime.UserId);

        Assert.True((await service.PublishAsync(publish, default)).IsSuccess);
        runtime.Agent.Instructions = "Second policy.";
        Assert.True((await service.PublishAsync(publish, default)).IsSuccess);

        var versions = await runtime.Db.AgentVersion.AsNoTracking().OrderBy(item => item.Number).ToListAsync();
        Assert.Equal([1, 2], versions.Select(item => item.Number));
        Assert.Equal("Second policy.", AgentVersions.Read(versions[1].Snapshot)!.Instructions);
        Assert.Equal(runtime.UserId, versions[1].PublishedByUserId);
    }

    [Fact]
    public void An_output_needs_an_initial_message_and_valid_enum_values()
    {
        Assert.Contains("initial message", AgentSessionSetupRules.Check(new(Output: [new("priority")])));
        Assert.Contains("1 to 20 distinct values", AgentSessionSetupRules.Check(new(InitialMessage: "x", Output: [new("p", AgentOutputType.Enum)])));
        Assert.Null(AgentSessionSetupRules.Check(new(InitialMessage: "x", Output: [new("p", AgentOutputType.Enum, Values: ["a", "b"])])));
    }

    private static void Version(RuntimeFixture runtime, int number, string instructions) => runtime.Db.Add(new AgentVersionEntity
    {
        TenantId = runtime.Agent.TenantId,
        AgentId = runtime.Agent.Id,
        Number = number,
        Snapshot = AgentVersions.Write(AgentVersions.Capture(runtime.Agent) with { Instructions = instructions }),
        PublishedByUserId = runtime.UserId
    });

    private sealed class PrincipalAllowed(bool allowed = true) : Lumora.Core.Application.Features.Agents.Access.IDelegatedPrincipalService
    {
        public Task<bool> CanContinueAsync(Guid tenantId, Guid userId, IReadOnlyCollection<Guid> agentIds, CancellationToken cancellationToken) =>
            Task.FromResult(allowed);
    }
}
