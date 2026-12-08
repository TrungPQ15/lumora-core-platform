using Lumora.Core.Infrastructure.Persistence;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Lumora.Core.Api.Features.Agents.Services;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Validators;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Features.Agents.Options;
using Lumora.Core.Infrastructure.Features.Agents.Services;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class AgentGroupTests
{
    private const string AssignDev = "{\"action\":\"assign\",\"member\":\"Dev\",\"task\":\"Write the API\"}";
    private const string Wait = "{\"action\":\"wait\"}";

    private static string Finish(string message) => $"{{\"action\":\"finish\",\"message\":\"{message}\"}}";

    [Fact]
    public async Task A_member_with_functions_answers_through_them_and_its_reply_carries_the_trace()
    {
        using var fixture = new Fixture();
        await using (var db = fixture.NewDb())
        {
            db.Add(new AgentOntologyFunctionEntity
            {
                TenantId = fixture.TenantId,
                AgentId = fixture.Dev.Id,
                FunctionApiName = OntologyFunctionApiNames.KnowledgeSearch
            });
            db.Add(new AgentKnowledgeFileEntity
            {
                TenantId = fixture.TenantId,
                AgentId = fixture.Dev.Id,
                UploadedByUserId = fixture.UserId,
                FileName = "api.md",
                Status = KnowledgeFileStatus.Indexed,
                ProviderFileId = "pf-api"
            });
            await db.SaveChangesAsync();
        }
        fixture.Search.Hits.Add(new("pf-api", "api.md", "The login API uses REST with JSON bodies.", 0.9));
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "How should the login API look?");
        fixture.Provider.Reply(AssignDev);
        fixture.Provider.CallFunction("call_1", "knowledge_search", "{\"query\":\"login API style\"}");
        fixture.Provider.Reply("Use REST with JSON bodies [S1].");
        fixture.Provider.Reply(Finish("Done."));

        await fixture.ProcessAsync(sent.Run!.Id);

        // The coordinator only routes and gets no hosted File Search; Dev gets its function, then answers the result.
        var requests = fixture.Provider.Requests;
        Assert.Null(requests[0].Tools);
        Assert.Null(requests[0].VectorStoreIds);
        Assert.Contains("Can search 1 knowledge file of its own.", requests[0].Instructions);
        Assert.Equal("knowledge_search", Assert.Single(requests[1].Tools!).Name);
        Assert.Null(requests[1].VectorStoreIds);
        Assert.Contains("[S1] api.md", Assert.Single(requests[2].ToolResults!).Content);
        Assert.Equal(["login API style"], fixture.Search.Queries);

        await using var check = fixture.NewDb();
        var reply = await check.AgentGroupMessage.SingleAsync(message => message.AgentId == fixture.Dev.Id);
        var trace = await check.AgentRun.Include(run => run.Steps).SingleAsync();
        Assert.Equal((AgentRunStatus.Completed, (Guid?)reply.ConversationId, (Guid?)reply.Id, (Guid?)null, fixture.Dev.Id, fixture.UserId),
            (trace.Status, trace.GroupConversationId, trace.GroupMessageId, trace.SessionId, trace.AgentId, trace.UserId));
        Assert.Equal((2, 20L), (trace.ModelCallCount, trace.InputTokenCount!.Value));
        var step = Assert.Single(trace.Steps);
        Assert.Equal((OntologyFunctionApiNames.KnowledgeSearch, AgentRunStepStatus.Succeeded), (step.Name, step.Status));

        // The conversation's messages carry the trace summary and the sources.
        var page = await fixture.Conversations().ListMessagesAsync(fixture.TenantId, fixture.UserId, group.Id, reply.ConversationId,
            null, 20, default);
        var listed = page.Value!.Items.Single(message => message.Id == reply.Id);
        Assert.Equal(OntologyFunctionApiNames.KnowledgeSearch, Assert.Single(listed.Run!.Steps).Name);
        Assert.Equal(("S1", "api.md"), (Assert.Single(listed.Citations!).Marker, listed.Citations![0].FileName));
        Assert.All(page.Value.Items.Where(message => message.Id != reply.Id), message => Assert.Null(message.Run));

        // The step details (input and output) load through the conversation; another conversation or person gets none.
        var detail = await fixture.Conversations().GetRunAsync(fixture.TenantId, fixture.UserId, group.Id, reply.ConversationId, trace.Id, default);
        Assert.True(detail.IsSuccess, detail.Error?.Message);
        Assert.Contains("login API style", Assert.Single(detail.Value!.Steps).Input);
        Assert.False((await fixture.Conversations().GetRunAsync(fixture.TenantId, Guid.NewGuid(), group.Id, reply.ConversationId, trace.Id, default)).IsSuccess);
    }

    [Fact]
    public async Task Create_validates_coordinator_size_and_member_availability()
    {
        using var fixture = new Fixture();

        var notMember = await fixture.Groups().CreateAsync(fixture.TenantId, fixture.UserId,
            new("Team", null, fixture.Qa.Id, [new(fixture.Pm.Id), new(fixture.Dev.Id)]), default);
        var single = await fixture.Groups().CreateAsync(fixture.TenantId, fixture.UserId,
            new("Team", null, fixture.Pm.Id, [new(fixture.Pm.Id)]), default);
        fixture.Access.Denied.Add(fixture.Qa.Id);
        var denied = await fixture.Groups().CreateAsync(fixture.TenantId, fixture.UserId,
            new("Team", null, fixture.Pm.Id, [new(fixture.Pm.Id), new(fixture.Qa.Id)]), default);
        fixture.Access.Denied.Clear();
        await fixture.UpdateAgentAsync(fixture.Dev.Id, agent => agent.Status = AgentStatus.Archived);
        var archived = await fixture.Groups().CreateAsync(fixture.TenantId, fixture.UserId,
            new("Team", null, fixture.Pm.Id, [new(fixture.Pm.Id), new(fixture.Dev.Id)]), default);
        var unknown = await fixture.Groups().CreateAsync(fixture.TenantId, fixture.UserId,
            new("Team", null, fixture.Pm.Id, [new(fixture.Pm.Id), new(Guid.NewGuid())]), default);

        Assert.Equal(AgentGroupErrors.CoordinatorNotMember, notMember.Error);
        Assert.False(single.IsSuccess);
        Assert.Equal(AgentGroupErrors.MemberUnavailable("QA"), denied.Error);
        Assert.Equal(AgentGroupErrors.MemberUnavailable("Dev"), archived.Error);
        Assert.Equal(AgentErrors.NotFound, unknown.Error);
        await using var db = fixture.NewDb();
        Assert.Empty(await db.AgentGroup.IgnoreQueryFilters().ToArrayAsync());
    }

    [Fact]
    public async Task Create_orders_members_and_uses_each_agent_profile_as_its_role()
    {
        using var fixture = new Fixture();

        var group = await fixture.CreateGroupAsync();

        Assert.Equal([fixture.Pm.Id, fixture.Dev.Id, fixture.Qa.Id], group.Members.Select(member => member.AgentId));
        Assert.True(group.Members[0].IsCoordinator);
        Assert.All(group.Members, member => Assert.True(member.IsAvailable));
        Assert.Equal(["Coordinates work", "Writes code", "Tests features"],
            group.Members.Select(member => member.Description));
    }

    [Fact]
    public async Task Each_new_message_without_conversation_starts_a_separate_history()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();

        var first = await fixture.SendAsync(group.Id, "First topic");
        var second = await fixture.SendAsync(group.Id, "Second topic");
        var listed = await fixture.Conversations().ListConversationsAsync(
            fixture.TenantId, fixture.UserId, group.Id, null, 30, default);

        Assert.NotEqual(first.Conversation.Id, second.Conversation.Id);
        Assert.Equal(1, first.Message.Sequence);
        Assert.Equal(1, second.Message.Sequence);
        Assert.Equal(2, listed.Value!.Items.Count);
        Assert.NotEqual(first.Run!.Id, second.Run!.Id);
        Assert.Equal(2, fixture.Signal.Count);
    }

    [Fact]
    public async Task Coordinator_assigns_member_then_finishes_with_scoped_usage_and_incremental_transcripts()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        await fixture.AddKnowledgeFileAsync(fixture.Dev.Id, KnowledgeFileStatus.Indexed);
        await fixture.AddKnowledgeFileAsync(fixture.Dev.Id, KnowledgeFileStatus.Indexed);
        await fixture.AddKnowledgeFileAsync(fixture.Qa.Id, KnowledgeFileStatus.Failed);
        var sent = await fixture.SendAsync(group.Id, "Build the login feature");
        fixture.Provider.Reply(AssignDev);
        fixture.Provider.Reply("API is ready.");
        fixture.Provider.Reply(Finish("Login feature is done."));

        await fixture.ProcessAsync(sent.Run!.Id);

        await using var db = fixture.NewDb();
        var messages = await db.AgentGroupMessage.OrderBy(message => message.Sequence).ToArrayAsync();
        Assert.Equal([1L, 2, 3, 4], messages.Select(message => message.Sequence));
        Assert.Equal((AgentGroupMessageSender.User, AgentGroupMessageKind.Message), (messages[0].Sender, messages[0].Kind));
        Assert.Equal((fixture.Pm.Id, AgentGroupMessageKind.Assignment, (Guid?)fixture.Dev.Id, "Write the API"),
            (messages[1].AgentId!.Value, messages[1].Kind, messages[1].TargetAgentId, messages[1].Content));
        Assert.Equal((fixture.Dev.Id, AgentGroupMessageKind.Message, "API is ready."),
            (messages[2].AgentId!.Value, messages[2].Kind, messages[2].Content));
        Assert.Equal((fixture.Pm.Id, AgentGroupMessageKind.Final, "Login feature is done."),
            (messages[3].AgentId!.Value, messages[3].Kind, messages[3].Content));
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal(AgentGroupRunStatus.Completed, run.Status);
        Assert.Equal(3, run.StepCount);
        Assert.NotNull(run.CompletedAt);
        var conversation = await db.AgentGroupConversation.SingleAsync();
        Assert.Equal((4, 4L, "Login feature is done."),
            (conversation.MessageCount, conversation.LastSequence, conversation.LastMessagePreview));
        var usage = await db.AiUsageRecord.OrderBy(record => record.CreatedAt).ToArrayAsync();
        Assert.Equal(messages.Skip(1).Select(message => (Guid?)message.Id).ToHashSet(),
            usage.Select(record => record.GroupMessageId).ToHashSet());
        Assert.All(usage, record => Assert.Null(record.SessionId));
        Assert.All(usage, record => Assert.Equal(run.Id, record.GroupRunId));
        Assert.All(messages.Skip(1), message => Assert.Equal((10L, 5L),
            (message.InputTokenCount!.Value, message.OutputTokenCount!.Value)));
        Assert.Equal(2, await db.AgentGroupParticipant.CountAsync());

        var requests = fixture.Provider.Requests;
        Assert.Equal(3, requests.Count);
        Assert.Null(requests[0].ProviderConversationId);
        // Dev has indexed files but did not select knowledge.search, so it cannot search them (no hosted File Search).
        Assert.Contains("- Dev — role: Writes code Has no knowledge to search.", requests[0].Instructions);
        Assert.Contains("- QA — role: Tests features Has no knowledge to search.", requests[0].Instructions);
        Assert.Contains("- PM (you) — role: Coordinates work", requests[0].Instructions);
        Assert.DoesNotContain("m2", requests[0].Instructions);
        Assert.Contains("You are PM, the coordinator (PM)", requests[0].Instructions);
        Assert.Contains("full team member with your own expertise", requests[0].Instructions);
        Assert.Contains("Never restate, copy or summarize", requests[0].Instructions);
        Assert.Contains("{\"action\":\"wait\"}", requests[0].Instructions);
        Assert.Contains("{\"action\":\"discuss\"", requests[0].Instructions);
        Assert.Contains("can browse the internet", requests[0].Instructions);
        Assert.Contains("write member names exactly as listed above", requests[0].Instructions);
        Assert.Contains("Build the login feature", requests[0].Message);
        Assert.Contains("Your role: Writes code", requests[1].Instructions);
        Assert.Contains(AgentGroupPrompts.DeclineMarker, requests[1].Instructions);
        Assert.Contains("Skip greetings and self-introductions", requests[1].Instructions);
        Assert.Contains("Build on what was already said", requests[1].Instructions);
        Assert.Contains("PM leads the team", requests[1].Instructions);
        Assert.Contains("PM assigned you this task:\nWrite the API", requests[1].Message);
        Assert.Null(requests[1].VectorStoreIds);
        Assert.Equal(requests[0].ProviderConversationId ?? "conv-1", requests[2].ProviderConversationId);
        Assert.Contains("API is ready.", requests[2].Message);
        Assert.DoesNotContain("Build the login feature", requests[2].Message);
        Assert.DoesNotContain("assigned a task", requests[2].Message);
    }

    [Fact]
    public async Task Mentions_and_explicit_targets_route_directly_to_one_member()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();

        var mention = await fixture.SendAsync(group.Id, "@dev, can you review this?");
        var prefix = await fixture.SendAsync(group.Id, "@Devx please look");
        var explicitTarget = await fixture.SendAsync(group.Id, "Please test it", fixture.Qa.Id);
        var coordinatorTarget = await fixture.SendAsync(group.Id, "Plan it", fixture.Pm.Id);
        var outsider = await fixture.Conversations().SendAsync(fixture.TenantId, fixture.UserId, group.Id,
            new(null, "Hi", Guid.NewGuid(), Guid.NewGuid()), default);
        fixture.Provider.Reply("Reviewed.");

        await fixture.ProcessAsync(mention.Run!.Id);

        Assert.Equal(fixture.Dev.Id, mention.Message.TargetAgentId);
        Assert.Equal(AgentGroupRunStep.Member, mention.Run.Step);
        Assert.Null(prefix.Message.TargetAgentId);
        Assert.Equal(AgentGroupRunStep.Coordinator, prefix.Run!.Step);
        Assert.Equal(fixture.Qa.Id, explicitTarget.Message.TargetAgentId);
        Assert.Equal(AgentGroupRunStep.Member, explicitTarget.Run!.Step);
        Assert.Null(coordinatorTarget.Message.TargetAgentId);
        Assert.Equal(AgentGroupErrors.TargetNotMember, outsider.Error);
        var request = Assert.Single(fixture.Provider.Requests);
        Assert.Contains("addressed you directly", request.Message);
        Assert.Contains("You are Dev", request.Instructions);
        await using var db = fixture.NewDb();
        var run = await db.AgentGroupRun.SingleAsync(item => item.Id == mention.Run.Id);
        Assert.Equal((AgentGroupRunStatus.Completed, 1), (run.Status, run.StepCount));
        var reply = await db.AgentGroupMessage.SingleAsync(message => message.RunId == run.Id);
        Assert.Equal((fixture.Dev.Id, "Reviewed."), (reply.AgentId!.Value, reply.Content));
    }

    [Fact]
    public async Task Invalid_coordinator_action_is_repaired_once_and_tokens_are_summed()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Hello");
        fixture.Provider.Reply("I think the answer is yes.");
        fixture.Provider.Reply("```json\n" + Finish("Yes.") + "\n```");

        await fixture.ProcessAsync(sent.Run!.Id);

        Assert.Equal(2, fixture.Provider.Requests.Count);
        Assert.Contains("not a valid action", fixture.Provider.Requests[1].Message);
        Assert.Equal("conv-1", fixture.Provider.Requests[1].ProviderConversationId);
        await using var db = fixture.NewDb();
        var final = await db.AgentGroupMessage.SingleAsync(message => message.Kind == AgentGroupMessageKind.Final);
        Assert.Equal("Yes.", final.Content);
        var usage = await db.AiUsageRecord.SingleAsync();
        Assert.Equal((final.Id, 20L, 10L), (usage.GroupMessageId!.Value, usage.InputTokenCount!.Value, usage.OutputTokenCount!.Value));
        Assert.Equal(2, (await db.AgentGroupParticipant.SingleAsync()).CallCount);
    }

    [Fact]
    public async Task Coordinator_that_stays_invalid_fails_the_run()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Hello");
        fixture.Provider.Reply("No JSON here.");
        fixture.Provider.Reply("{\"action\":\"assign\",\"member\":\"m1\",\"task\":\"Self\"}");

        await fixture.ProcessAsync(sent.Run!.Id);

        await using var db = fixture.NewDb();
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.Failed, AgentGroupRunProcessor.InvalidActionCode), (run.Status, run.ErrorCode));
        var error = await db.AgentGroupMessage.SingleAsync(message => message.Kind == AgentGroupMessageKind.Error);
        Assert.Equal((AgentGroupMessageSender.System, (Guid?)fixture.Pm.Id), (error.Sender, error.AgentId));
        Assert.Equal(20L, (await db.AiUsageRecord.SingleAsync()).InputTokenCount);
    }

    [Fact]
    public async Task Repeated_assignment_pauses_for_the_user()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Build it");
        fixture.Provider.Reply(AssignDev);
        fixture.Provider.Reply("Done.");
        fixture.Provider.Reply("{\"action\":\"assign\",\"member\":\"Dev\",\"task\":\"  write THE   api \"}");

        await fixture.ProcessAsync(sent.Run!.Id);

        await using var db = fixture.NewDb();
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.WaitingForUser, 3), (run.Status, run.StepCount));
        var last = await db.AgentGroupMessage.OrderByDescending(message => message.Sequence).FirstAsync();
        Assert.Equal(AgentGroupMessageKind.Notice, last.Kind);
        Assert.Contains("repeated the same assignment to Dev", last.Content);
    }

    [Fact]
    public async Task Declined_member_returns_work_to_coordinator_who_cannot_reassign_it()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Find the price of product A online");
        fixture.Provider.Reply(AssignDev);
        fixture.Provider.Reply("**[CANNOT_HELP]** — Không có internet.");
        fixture.Provider.Reply("{\"action\":\"assign\",\"member\":\"m2\",\"task\":\"Search again\"}");
        fixture.Provider.Reply(Finish("Nhóm không thể tra giá trực tuyến."));

        await fixture.ProcessAsync(sent.Run!.Id);

        var requests = fixture.Provider.Requests;
        Assert.Equal(4, requests.Count);
        Assert.Contains("Dev declined the task: Không có internet.", requests[2].Message);
        Assert.Contains("Dev already said they cannot do this", requests[3].Message);
        await using var db = fixture.NewDb();
        var messages = await db.AgentGroupMessage.OrderBy(message => message.Sequence).ToArrayAsync();
        Assert.Equal([AgentGroupMessageKind.Message, AgentGroupMessageKind.Assignment, AgentGroupMessageKind.Declined,
            AgentGroupMessageKind.Final], messages.Select(message => message.Kind));
        Assert.Equal((fixture.Dev.Id, "Không có internet."), (messages[2].AgentId!.Value, messages[2].Content));
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.Completed, 3), (run.Status, run.StepCount));
        var finalUsage = await db.AiUsageRecord.SingleAsync(record => record.GroupMessageId == messages[3].Id);
        Assert.Equal((20L, 10L), (finalUsage.InputTokenCount!.Value, finalUsage.OutputTokenCount!.Value));
    }

    [Fact]
    public async Task Coordinator_that_keeps_assigning_a_declined_member_pauses()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Find the price online");
        fixture.Provider.Reply(AssignDev);
        fixture.Provider.Reply("[CANNOT_HELP]");
        fixture.Provider.Reply("{\"action\":\"assign\",\"member\":\"m2\",\"task\":\"Search again\"}");
        fixture.Provider.Reply("{\"action\":\"assign\",\"member\":\"Dev\",\"task\":\"Please try\"}");

        await fixture.ProcessAsync(sent.Run!.Id);

        await using var db = fixture.NewDb();
        Assert.Equal(AgentGroupRunStatus.WaitingForUser, (await db.AgentGroupRun.SingleAsync()).Status);
        var declined = await db.AgentGroupMessage.SingleAsync(message => message.Kind == AgentGroupMessageKind.Declined);
        Assert.Equal(AgentGroupRunProcessor.NoDeclineReason, declined.Content);
        var last = await db.AgentGroupMessage.OrderByDescending(message => message.Sequence).FirstAsync();
        Assert.Equal(AgentGroupMessageKind.Notice, last.Kind);
        Assert.Contains("kept assigning the task to Dev", last.Content);
        Assert.Equal(1, await db.AgentGroupMessage.CountAsync(message => message.Kind == AgentGroupMessageKind.Assignment));
    }

    [Fact]
    public async Task Mentioned_member_that_declines_hands_the_request_to_the_coordinator()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "@qa what does product A cost today?");
        fixture.Provider.Reply("[CANNOT_HELP]: I only know my test plans.");
        fixture.Provider.Reply(Finish("Nobody here has live prices."));

        await fixture.ProcessAsync(sent.Run!.Id);

        Assert.Contains("You are QA", fixture.Provider.Requests[0].Instructions);
        Assert.Contains("QA declined the task: I only know my test plans.", fixture.Provider.Requests[1].Message);
        await using var db = fixture.NewDb();
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.Completed, 2), (run.Status, run.StepCount));
        Assert.Equal("Nobody here has live prices.",
            (await db.AgentGroupMessage.SingleAsync(message => message.Kind == AgentGroupMessageKind.Final)).Content);
    }

    [Fact]
    public async Task Coordinator_stays_silent_when_a_member_already_asked_the_user()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Plan the launch");
        fixture.Provider.Reply(AssignDev);
        fixture.Provider.Reply("Which launch date and which markets?");
        fixture.Provider.Reply(Wait);

        await fixture.ProcessAsync(sent.Run!.Id);

        await using var db = fixture.NewDb();
        var messages = await db.AgentGroupMessage.OrderBy(message => message.Sequence).ToArrayAsync();
        Assert.Equal([AgentGroupMessageKind.Message, AgentGroupMessageKind.Assignment, AgentGroupMessageKind.Message],
            messages.Select(message => message.Kind));
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.WaitingForUser, 3, (string?)null), (run.Status, run.StepCount, run.ErrorCode));
        var conversation = await db.AgentGroupConversation.SingleAsync();
        Assert.Equal((3, "Which launch date and which markets?"), (conversation.MessageCount, conversation.LastMessagePreview));
        var silent = await db.AiUsageRecord.SingleAsync(record => record.GroupMessageId == null);
        Assert.Equal((fixture.Pm.Id, (Guid?)run.Id, 10L, (Guid?)null),
            (silent.AgentId, silent.GroupRunId, silent.InputTokenCount!.Value, silent.SessionId));
        Assert.Equal(3, await db.AiUsageRecord.CountAsync());
    }

    [Fact]
    public async Task Coordinator_cannot_wait_before_anyone_answered_the_user()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Hello team");
        fixture.Provider.Reply(Wait);
        fixture.Provider.Reply(Wait);

        await fixture.ProcessAsync(sent.Run!.Id);

        Assert.Contains("Nobody has replied to the user's latest message yet", fixture.Provider.Requests[1].Message);
        await using var db = fixture.NewDb();
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.Failed, AgentGroupRunProcessor.InvalidActionCode), (run.Status, run.ErrorCode));
        var error = await db.AgentGroupMessage.SingleAsync(message => message.Kind == AgentGroupMessageKind.Error);
        var usage = await db.AiUsageRecord.SingleAsync();
        Assert.Equal((error.Id, 20L, 10L),
            (usage.GroupMessageId!.Value, usage.InputTokenCount!.Value, usage.OutputTokenCount!.Value));
    }

    [Fact]
    public async Task Discussion_lets_each_member_build_on_earlier_replies_before_the_lead_concludes()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Cả nhóm thấy kế hoạch ra mắt này thế nào?");
        fixture.Provider.Reply("{\"action\":\"discuss\",\"members\":[\"Dev\",\"PM\",\"@qa\",\"Dev\"]," +
            "\"message\":\"Dev, QA: your views on the launch plan?\"}");
        fixture.Provider.Reply("Ship on Monday.");
        fixture.Provider.Reply("I agree with Dev, but add a smoke test first.");
        fixture.Provider.Reply(Finish("My view: Monday works once QA's smoke test passes."));

        await fixture.ProcessAsync(sent.Run!.Id);

        await using var db = fixture.NewDb();
        var messages = await db.AgentGroupMessage.OrderBy(message => message.Sequence).ToArrayAsync();
        Assert.Equal([(AgentGroupMessageKind.Message, (Guid?)null), (AgentGroupMessageKind.Message, fixture.Pm.Id),
                (AgentGroupMessageKind.Message, fixture.Dev.Id), (AgentGroupMessageKind.Message, fixture.Qa.Id),
                (AgentGroupMessageKind.Final, fixture.Pm.Id)],
            messages.Select(message => (message.Kind, message.AgentId)));
        Assert.Equal("Dev, QA: your views on the launch plan?", messages[1].Content);
        Assert.Null(messages[1].TargetAgentId);
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.Completed, 4), (run.Status, run.StepCount));
        Assert.Empty(run.DiscussionAgentIds);
        Assert.Contains(AgentGroupPrompts.DiscussionKey([fixture.Qa.Id, fixture.Dev.Id],
            "dev, qa:  your views on the launch plan?"), run.AssignmentKeys);

        var requests = fixture.Provider.Requests;
        Assert.Equal(4, requests.Count);
        Assert.Contains("PM asked the team for their views:\nDev, QA: your views on the launch plan?", requests[1].Message);
        Assert.Contains("Still to speak after you: QA.", requests[1].Message);
        Assert.DoesNotContain("Colleagues have already replied", requests[1].Message);
        Assert.Contains("You are QA", requests[2].Instructions);
        Assert.Contains("Dev: Ship on Monday.", requests[2].Message);
        Assert.Contains("You speak last before PM concludes. Colleagues have already replied above", requests[2].Message);
        Assert.Contains("Ship on Monday.", requests[3].Message);
        Assert.Contains("QA: I agree with Dev, but add a smoke test first.", requests[3].Message);
    }

    [Fact]
    public async Task Member_asks_a_colleague_directly_who_answers_next_before_the_lead_concludes()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Can we launch on Monday?");
        fixture.Provider.Reply("{\"action\":\"discuss\",\"members\":[\"Dev\"],\"message\":\"Is Monday realistic?\"}");
        fixture.Provider.Reply("The code is ready. @qa can you finish testing by Sunday?");
        fixture.Provider.Reply("Only if the build is ready on Friday.");
        fixture.Provider.Reply(Finish("Monday, with the build on Friday."));

        await fixture.ProcessAsync(sent.Run!.Id);

        await using var db = fixture.NewDb();
        var messages = await db.AgentGroupMessage.OrderBy(message => message.Sequence).ToArrayAsync();
        Assert.Equal([(AgentGroupMessageKind.Message, (Guid?)null, (Guid?)null),
                (AgentGroupMessageKind.Message, fixture.Pm.Id, null), (AgentGroupMessageKind.Message, fixture.Dev.Id, fixture.Qa.Id),
                (AgentGroupMessageKind.Message, fixture.Qa.Id, null), (AgentGroupMessageKind.Final, fixture.Pm.Id, null)],
            messages.Select(message => (message.Kind, message.AgentId, message.TargetAgentId)));
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.Completed, 4), (run.Status, run.StepCount));
        Assert.Empty(run.DiscussionAgentIds);

        var requests = fixture.Provider.Requests;
        Assert.Contains("@ followed by their exact name", requests[1].Instructions);
        Assert.Contains("You are QA", requests[2].Instructions);
        Assert.Contains("Dev addressed you directly in the last message", requests[2].Message);
        Assert.Contains("Dev (to QA): The code is ready.", requests[2].Message);
        Assert.Contains("QA: Only if the build is ready on Friday.", requests[3].Message);
    }

    [Fact]
    public async Task Members_hand_the_word_over_a_limited_number_of_times_per_request()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Plan the release");
        fixture.Provider.Reply(AssignDev);
        for (var turn = 0; turn <= AgentGroupPrompts.MaxHandoffsPerRequest; turn++)
            fixture.Provider.Reply(turn % 2 == 0 ? $"Point {turn}, @QA what do you think?" : $"Point {turn}, @Dev agreed?");
        fixture.Provider.Reply(Finish("Plan agreed."));

        await fixture.ProcessAsync(sent.Run!.Id);

        await using var db = fixture.NewDb();
        var replies = await db.AgentGroupMessage
            .Where(message => message.Kind == AgentGroupMessageKind.Message && message.AgentId != null)
            .OrderBy(message => message.Sequence).Select(message => message.TargetAgentId).ToArrayAsync();
        Assert.Equal(AgentGroupPrompts.MaxHandoffsPerRequest + 1, replies.Length);
        Assert.Equal(AgentGroupPrompts.MaxHandoffsPerRequest, replies.Count(target => target is not null));
        Assert.Null(replies[^1]);
        Assert.Equal(AgentGroupRunStatus.Completed, (await db.AgentGroupRun.SingleAsync()).Status);
        Assert.Equal(AgentGroupPrompts.MaxHandoffsPerRequest + 3, fixture.Provider.Requests.Count);
    }

    [Fact]
    public void Addressed_colleague_is_the_first_real_mention_of_another_member()
    {
        var members = new[] { "PM", "Dev", "QA", "Dev Lead" }.Select((name, index) => new AgentGroupMemberEntity
        {
            AgentId = Guid.NewGuid(),
            SortOrder = index,
            Agent = new AgentEntity { Name = name }
        }).ToArray();
        Guid? Addressed(string text) => AgentGroupPrompts.AddressedColleague(text, members, members[1].AgentId, members[0].AgentId);

        Assert.Equal(members[2].AgentId, Addressed("Looks fine. @qa, can you check the edge cases?"));
        Assert.Equal(members[3].AgentId, Addressed("@Dev Lead please review, then @QA tests it."));
        Assert.Equal(members[2].AgentId, Addressed("@QA first, then @Dev Lead."));
        Assert.Null(Addressed("I agree with QA."));
        Assert.Null(Addressed("Mail ops@qa.io or see @QAteam."));
        Assert.Null(Addressed("Use `@QA` in code:\n```\n@QA\n```"));
        Assert.Null(Addressed("@PM, your call."));
        Assert.Null(Addressed("@Dev talking to myself."));
    }

    [Fact]
    public async Task Declining_discussion_member_passes_to_the_next_speaker()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "What will product A cost next year?");
        fixture.Provider.Reply("{\"action\":\"discuss\",\"members\":[\"Dev\",\"QA\"],\"message\":\"Any estimate?\"}");
        fixture.Provider.Reply("[CANNOT_HELP] I only know the code base.");
        fixture.Provider.Reply("No reliable estimate from testing data.");
        fixture.Provider.Reply(Finish("Nobody here can forecast prices."));

        await fixture.ProcessAsync(sent.Run!.Id);

        Assert.Contains("You are QA", fixture.Provider.Requests[2].Instructions);
        await using var db = fixture.NewDb();
        Assert.Equal([AgentGroupMessageKind.Message, AgentGroupMessageKind.Message, AgentGroupMessageKind.Declined,
                AgentGroupMessageKind.Message, AgentGroupMessageKind.Final],
            await db.AgentGroupMessage.OrderBy(message => message.Sequence).Select(message => message.Kind).ToArrayAsync());
        Assert.Equal(AgentGroupRunStatus.Completed, (await db.AgentGroupRun.SingleAsync()).Status);
    }

    [Fact]
    public async Task Repeated_discussion_pauses_for_the_user()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Thoughts?");
        const string discuss = "{\"action\":\"discuss\",\"members\":[\"QA\"],\"message\":\"Thoughts on testing?\"}";
        fixture.Provider.Reply(discuss);
        fixture.Provider.Reply("Test the login first.");
        fixture.Provider.Reply(discuss);

        await fixture.ProcessAsync(sent.Run!.Id);

        await using var db = fixture.NewDb();
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.WaitingForUser, 3), (run.Status, run.StepCount));
        var last = await db.AgentGroupMessage.OrderByDescending(message => message.Sequence).FirstAsync();
        Assert.Equal(AgentGroupMessageKind.Notice, last.Kind);
        Assert.Contains("opened the same discussion again", last.Content);
    }

    [Fact]
    public async Task First_coordinator_action_titles_a_new_conversation_once()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        const string question = "Sửa câu tiếng Anh sau và giải thích thật ngắn: \"She don't like go to school yesterday.\"";
        var sent = await fixture.SendAsync(group.Id, question);
        Assert.Equal(ConversationTitles.Fallback(question), sent.Conversation.Title);
        Assert.EndsWith("…", sent.Conversation.Title);
        fixture.Provider.Reply("{\"action\":\"finish\",\"message\":\"Done.\",\"title\":\"\\\"Sửa câu tiếng Anh\\\"\"}");
        await fixture.ProcessAsync(sent.Run!.Id);
        var next = await fixture.SendAsync(group.Id, "Thanks", conversationId: sent.Conversation.Id);
        fixture.Provider.Reply("{\"action\":\"finish\",\"message\":\"You're welcome.\",\"title\":\"Other\"}");
        await fixture.ProcessAsync(next.Run!.Id);

        Assert.Contains("\"title\" field", fixture.Provider.Requests[0].Message);
        Assert.DoesNotContain("\"title\" field", fixture.Provider.Requests[1].Message);
        await using var db = fixture.NewDb();
        Assert.Equal("Sửa câu tiếng Anh", (await db.AgentGroupConversation.SingleAsync()).Title);
    }

    [Fact]
    public async Task Renamed_conversation_keeps_the_user_title()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Hello there");
        await fixture.Conversations().UpdateConversationAsync(fixture.TenantId, fixture.UserId, group.Id,
            sent.Conversation.Id, new("My title", AgentChatSessionStatus.Active), default);
        fixture.Provider.Reply("{\"action\":\"finish\",\"message\":\"Hi.\",\"title\":\"Greeting\"}");

        await fixture.ProcessAsync(sent.Run!.Id);

        Assert.DoesNotContain("\"title\" field", fixture.Provider.Requests[0].Message);
        await using var db = fixture.NewDb();
        Assert.Equal("My title", (await db.AgentGroupConversation.SingleAsync()).Title);
    }

    [Fact]
    public async Task Delete_all_conversations_keeps_the_group_and_other_groups()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var other = await fixture.CreateGroupAsync("Other team", [fixture.Pm, fixture.Qa]);
        var done = await fixture.SendAsync(group.Id, "Hello");
        fixture.Provider.Reply(Finish("Hi."));
        await fixture.ProcessAsync(done.Run!.Id);
        var queued = await fixture.SendAsync(group.Id, "Second topic");
        var kept = await fixture.SendAsync(other.Id, "Keep me");

        var deleted = await fixture.Conversations().DeleteAllConversationsAsync(
            fixture.TenantId, fixture.UserId, group.Id, default);
        var missing = await fixture.Conversations().DeleteAllConversationsAsync(
            fixture.TenantId, fixture.UserId, Guid.NewGuid(), default);

        Assert.Equal(2, deleted.Value);
        Assert.Equal(AgentGroupErrors.NotFound, missing.Error);
        Assert.Equal(["conv-1"], fixture.Cleanup.DeletedConversations);
        Assert.True((await fixture.Groups().GetAsync(fixture.TenantId, fixture.UserId, group.Id, default)).IsSuccess);
        var listed = await fixture.Conversations().ListConversationsAsync(
            fixture.TenantId, fixture.UserId, group.Id, null, 30, default);
        Assert.Empty(listed.Value!.Items);
        await using var db = fixture.NewDb();
        Assert.Equal(AgentGroupRunStatus.Stopped, (await db.AgentGroupRun.SingleAsync(run => run.Id == queued.Run!.Id)).Status);
        Assert.Equal(kept.Conversation.Id, (await db.AgentGroupConversation.SingleAsync()).Id);
        var fresh = await fixture.SendAsync(group.Id, "Start again");
        Assert.Equal(1, fresh.Message.Sequence);
    }

    [Theory]
    [InlineData("[CANNOT_HELP] No internet.", true, "No internet.")]
    [InlineData("  **[cannot_help]**: Outside my files", true, "Outside my files")]
    [InlineData("> [CANNOT_HELP] — Cần dữ liệu trực tuyến", true, "Cần dữ liệu trực tuyến")]
    [InlineData("[CANNOT_HELP]", true, "")]
    [InlineData("I can help. [CANNOT_HELP] is not at the start", false, "")]
    public void Decline_marker_is_recognized_only_at_the_start(string text, bool declined, string reason)
    {
        Assert.Equal(declined, AgentGroupPrompts.TryParseDecline(text, out var parsed));
        Assert.Equal(reason, parsed);
    }

    [Theory]
    [InlineData("  \"Sửa câu tiếng Anh.\" ", "Sửa câu tiếng Anh")]
    [InlineData("Title: **Plan the launch**", "Plan the launch")]
    [InlineData("# Báo giá sản phẩm A", "Báo giá sản phẩm A")]
    [InlineData("{\"title\":\"x\"}", null)]
    [InlineData("   ", null)]
    public void Suggested_titles_are_cleaned_or_rejected(string suggestion, string? expected) =>
        Assert.Equal(expected, ConversationTitles.Clean(suggestion));

    [Fact]
    public void Fallback_title_collapses_whitespace_and_cuts_at_a_word()
    {
        Assert.Equal("Hello world", ConversationTitles.Fallback("  Hello \n\t world "));
        var title = ConversationTitles.Fallback(string.Join(' ', Enumerable.Repeat("word", 30)));
        Assert.True(title.Length <= ConversationTitles.FallbackLength + 1);
        Assert.EndsWith("word…", title);
        Assert.Equal(new string('a', ConversationTitles.FallbackLength) + "…", ConversationTitles.Fallback(new string('a', 90)));
    }

    [Fact]
    public async Task User_nudge_while_a_member_works_reaches_the_coordinator()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Build it");
        fixture.Provider.Reply(AssignDev);
        var gate = fixture.Provider.Gate("Working ", "done.");
        fixture.Provider.Reply(Finish("Shipped with dark mode."));
        using var monitor = new AgentGroupRunMonitor();

        var processing = fixture.ProcessInBackgroundAsync(sent.Run!.Id, monitor);
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((fixture.Dev.Id, "Working "), monitor.Snapshot());
        var nudge = await fixture.SendAsync(group.Id, "Also add dark mode", conversationId: sent.Conversation.Id);
        gate.Release.SetResult();
        await processing.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(sent.Run.Id, nudge.Run!.Id);
        Assert.Contains("Also add dark mode", fixture.Provider.Requests[2].Message);
        await using var db = fixture.NewDb();
        Assert.Equal(AgentGroupRunStatus.Completed, (await db.AgentGroupRun.SingleAsync()).Status);
        var messages = await db.AgentGroupMessage.OrderBy(message => message.Sequence).ToArrayAsync();
        Assert.Equal([1L, 2, 3, 4, 5], messages.Select(message => message.Sequence));
        Assert.Equal(["Build it", "Write the API", "Also add dark mode", "Working done.", "Shipped with dark mode."],
            messages.Select(message => message.Content));
        Assert.Equal(5, (await db.AgentGroupConversation.SingleAsync()).MessageCount);
    }

    [Fact]
    public async Task User_nudge_during_final_answer_keeps_the_run_going()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Question one");
        var gate = fixture.Provider.Gate("{\"action\":\"finish\",", "\"message\":\"Answer one.\"}");
        fixture.Provider.Reply(Finish("Answer two."));

        var processing = fixture.ProcessInBackgroundAsync(sent.Run!.Id);
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await fixture.SendAsync(group.Id, "Question two", conversationId: sent.Conversation.Id);
        gate.Release.SetResult();
        await processing.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Contains("Question two", fixture.Provider.Requests[1].Message);
        Assert.DoesNotContain("Answer one.", fixture.Provider.Requests[1].Message);
        await using var db = fixture.NewDb();
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.Completed, 2), (run.Status, run.StepCount));
        Assert.Equal(["Question one", "Question two", "Answer one.", "Answer two."],
            await db.AgentGroupMessage.OrderBy(message => message.Sequence).Select(message => message.Content).ToArrayAsync());
    }

    [Fact]
    public async Task Stop_keeps_member_partial_and_retry_resumes_the_same_step()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Build it");
        fixture.Provider.Reply(AssignDev);
        var gate = fixture.Provider.Gate("Half of the answer", " never sent");
        using var monitor = new AgentGroupRunMonitor();

        var processing = fixture.ProcessInBackgroundAsync(sent.Run!.Id, monitor);
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var stop = await fixture.Conversations().StopAsync(fixture.TenantId, fixture.UserId, group.Id,
            sent.Conversation.Id, sent.Run.Id, default);
        Assert.True(stop.Value!.StopRequested);
        Assert.Equal(AgentGroupRunStatus.Running, stop.Value.Status);
        monitor.MarkStopRequested();
        await processing.WaitAsync(TimeSpan.FromSeconds(10));

        await using (var db = fixture.NewDb())
        {
            var run = await db.AgentGroupRun.SingleAsync();
            Assert.Equal((AgentGroupRunStatus.Stopped, AgentGroupRunStep.Member, (Guid?)fixture.Dev.Id, 1),
                (run.Status, run.Step, run.NextAgentId, run.StepCount));
            var messages = await db.AgentGroupMessage.OrderBy(message => message.Sequence).ToArrayAsync();
            Assert.Equal(("Half of the answer", AgentGroupMessageKind.Message), (messages[2].Content, messages[2].Kind));
            Assert.Equal((AgentGroupMessageKind.Notice, AgentGroupConversationService.StoppedNotice),
                (messages[3].Kind, messages[3].Content));
            Assert.Single(await db.AiUsageRecord.ToArrayAsync());
            Assert.Null(run.PartialContent);
        }

        var retry = await fixture.Conversations().RetryAsync(fixture.TenantId, fixture.UserId, group.Id,
            sent.Conversation.Id, sent.Run.Id, default);
        Assert.Equal(AgentGroupRunStatus.Queued, retry.Value!.Status);
        fixture.Provider.Reply("Full answer.");
        fixture.Provider.Reply(Finish("Done."));
        await fixture.ProcessAsync(sent.Run.Id);

        Assert.Contains("PM assigned you this task:\nWrite the API", fixture.Provider.Requests[2].Message);
        await using var after = fixture.NewDb();
        var completed = await after.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.Completed, 3, false), (completed.Status, completed.StepCount, completed.StopRequested));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stop_is_not_reported_as_a_provider_failure_when_the_provider_wraps_cancellation(bool throwWrapped)
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Build it");
        var gate = fixture.Provider.FailOnCancel(throwWrapped);
        using var monitor = new AgentGroupRunMonitor();

        var processing = fixture.ProcessInBackgroundAsync(sent.Run!.Id, monitor);
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await fixture.Conversations().StopAsync(fixture.TenantId, fixture.UserId, group.Id,
            sent.Conversation.Id, sent.Run.Id, default);
        monitor.MarkStopRequested();
        await processing.WaitAsync(TimeSpan.FromSeconds(10));

        await using var db = fixture.NewDb();
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.Stopped, AgentGroupRunStep.Coordinator, (string?)null),
            (run.Status, run.Step, run.ErrorCode));
        var messages = await db.AgentGroupMessage.OrderBy(message => message.Sequence).ToArrayAsync();
        Assert.DoesNotContain(messages, message => message.Kind == AgentGroupMessageKind.Error);
        Assert.Equal((AgentGroupMessageKind.Notice, AgentGroupConversationService.StoppedNotice),
            (messages[^1].Kind, messages[^1].Content));
    }

    [Fact]
    public async Task Stopping_a_queued_run_is_immediate_and_retry_requires_latest_run()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Hello");

        var stop = await fixture.Conversations().StopAsync(fixture.TenantId, fixture.UserId, group.Id,
            sent.Conversation.Id, sent.Run!.Id, default);
        var next = await fixture.SendAsync(group.Id, "Hello again", conversationId: sent.Conversation.Id);
        var retryOld = await fixture.Conversations().RetryAsync(fixture.TenantId, fixture.UserId, group.Id,
            sent.Conversation.Id, sent.Run.Id, default);

        Assert.Equal(AgentGroupRunStatus.Stopped, stop.Value!.Status);
        Assert.NotEqual(sent.Run.Id, next.Run!.Id);
        Assert.Equal(AgentGroupErrors.RunNotRetryable, retryOld.Error);
        await using var db = fixture.NewDb();
        var notice = await db.AgentGroupMessage.SingleAsync(message => message.Kind == AgentGroupMessageKind.Notice);
        Assert.Equal((2L, sent.Conversation.Id), (notice.Sequence, notice.ConversationId));
        Assert.Empty(fixture.Provider.Requests);
    }

    [Fact]
    public async Task Client_request_id_is_idempotent_and_cannot_cross_conversations()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var other = await fixture.CreateGroupAsync("Other team");
        var requestId = Guid.NewGuid();

        var first = await fixture.Conversations().SendAsync(fixture.TenantId, fixture.UserId, group.Id,
            new(null, "Hello", requestId, null), default);
        var replay = await fixture.Conversations().SendAsync(fixture.TenantId, fixture.UserId, group.Id,
            new(null, "Hello", requestId, null), default);
        var crossed = await fixture.Conversations().SendAsync(fixture.TenantId, fixture.UserId, other.Id,
            new(null, "Hello", requestId, null), default);

        Assert.Equal(first.Value!.Message.Id, replay.Value!.Message.Id);
        Assert.Equal(first.Value.Run!.Id, replay.Value.Run!.Id);
        Assert.Equal(AgentGroupErrors.ClientRequestReused, crossed.Error);
        await using var db = fixture.NewDb();
        Assert.Single(await db.AgentGroupMessage.ToArrayAsync());
        Assert.Single(await db.AgentGroupRun.ToArrayAsync());
    }

    [Fact]
    public async Task Provider_failure_fails_the_run_and_retry_continues()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Hello");
        fixture.Provider.Fail();

        await fixture.ProcessAsync(sent.Run!.Id);
        var state = await fixture.Conversations().GetStateAsync(fixture.TenantId, fixture.UserId, group.Id,
            sent.Conversation.Id, 1, default);
        var retry = await fixture.Conversations().RetryAsync(fixture.TenantId, fixture.UserId, group.Id,
            sent.Conversation.Id, sent.Run.Id, default);
        fixture.Provider.Reply(Finish("Hi there."));
        await fixture.ProcessAsync(sent.Run.Id);

        Assert.Equal((AgentGroupRunStatus.Failed, AgentGroupRunProcessor.ProviderErrorCode),
            (state.Value!.Run!.Status, state.Value.Run.ErrorCode));
        Assert.Equal(AgentGroupMessageKind.Error, Assert.Single(state.Value.Messages).Kind);
        Assert.True(retry.IsSuccess);
        await using var db = fixture.NewDb();
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.Completed, (string?)null), (run.Status, run.ErrorCode));
        Assert.DoesNotContain("could not respond", fixture.Provider.Requests[1].Message);
    }

    [Fact]
    public async Task Retry_returns_work_to_the_coordinator_when_the_assigned_member_was_removed()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Build the login feature");
        fixture.Provider.Reply(AssignDev);
        fixture.Provider.Fail();
        await fixture.ProcessAsync(sent.Run!.Id);

        var updated = await fixture.Groups().UpdateAsync(fixture.TenantId, fixture.UserId, group.Id,
            new("Product team", "Ship features", fixture.Pm.Id, [new(fixture.Pm.Id), new(fixture.Qa.Id)]),
            default);
        var retry = await fixture.Conversations().RetryAsync(fixture.TenantId, fixture.UserId, group.Id,
            sent.Conversation.Id, sent.Run.Id, default);
        fixture.Provider.Reply("{\"action\":\"assign\",\"member\":\"QA\",\"task\":\"Test the login\"}");
        fixture.Provider.Reply("Login works.");
        fixture.Provider.Reply(Finish("Login feature is done."));
        await fixture.ProcessAsync(sent.Run.Id);

        Assert.True(updated.IsSuccess);
        Assert.Equal(AgentGroupRunStep.Coordinator, retry.Value!.Step);
        await using var db = fixture.NewDb();
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal(AgentGroupRunStatus.Completed, run.Status);
        var replies = await db.AgentGroupMessage
            .Where(message => message.Kind == AgentGroupMessageKind.Message && message.AgentId != null)
            .Select(message => message.AgentId!.Value).ToArrayAsync();
        Assert.Equal([fixture.Qa.Id], replies);
        var requests = fixture.Provider.Requests;
        Assert.Equal(5, requests.Count);
        Assert.DoesNotContain("Dev", requests[2].Instructions);
        Assert.Contains("- QA — role: Tests features", requests[2].Instructions);
    }

    [Fact]
    public async Task Unavailable_member_fails_without_calling_the_provider()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "@Dev hello");
        await fixture.UpdateAgentAsync(fixture.Dev.Id, agent => agent.Status = AgentStatus.Archived);

        await fixture.ProcessAsync(sent.Run!.Id);
        var send = await fixture.Conversations().SendAsync(fixture.TenantId, fixture.UserId, group.Id,
            new(sent.Conversation.Id, "Retry", Guid.NewGuid(), null), default);

        Assert.Empty(fixture.Provider.Requests);
        Assert.Equal(AgentGroupErrors.MemberUnavailable("Dev"), send.Error);
        await using var db = fixture.NewDb();
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.Failed, AgentGroupRunProcessor.MemberUnavailableCode), (run.Status, run.ErrorCode));
    }

    [Fact]
    public async Task A_group_run_stops_when_its_starter_can_no_longer_use_the_next_member()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Plan the API");
        fixture.Provider.Reply(AssignDev);
        // Access to Dev is removed after the run was accepted (P8-D3: re-read before each turn).
        fixture.Access.Denied.Add(fixture.Dev.Id);

        await fixture.ProcessAsync(sent.Run!.Id);

        Assert.Single(fixture.Provider.Requests);
        await using var db = fixture.NewDb();
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.Failed, AgentGroupRunProcessor.AccessRevokedCode), (run.Status, run.ErrorCode));
        var notice = await db.AgentGroupMessage.SingleAsync(message => message.Kind == AgentGroupMessageKind.Error);
        Assert.Equal("The group stopped: the person who started it can no longer use Dev.", notice.Content);
    }

    [Fact]
    public async Task A_member_s_functions_stop_when_its_starter_leaves_the_tenant_during_the_turn()
    {
        using var fixture = new Fixture();
        await using (var db = fixture.NewDb())
        {
            db.Add(new AgentOntologyFunctionEntity
            {
                TenantId = fixture.TenantId,
                AgentId = fixture.Dev.Id,
                FunctionApiName = OntologyFunctionApiNames.KnowledgeSearch
            });
            await db.SaveChangesAsync();
        }
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "How should the login API look?");
        fixture.Provider.Reply(AssignDev);
        fixture.Provider.CallFunction("call_1", "knowledge_search", "{\"query\":\"login API style\"}");
        // Checks: the coordinator's turn, Dev's turn, then before Dev's function call, when the starter is gone.
        fixture.Membership.ActiveChecks = 2;

        await fixture.ProcessAsync(sent.Run!.Id);

        Assert.Equal(3, fixture.Membership.Checks);
        Assert.Empty(fixture.Search.Queries);
        await using var check = fixture.NewDb();
        var trace = await check.AgentRun.SingleAsync();
        Assert.Equal((AgentRunStatus.Failed, AgentRunErrorCodes.AccessRevoked), (trace.Status, trace.ErrorCode));
        var run = await check.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.Failed, AgentGroupRunProcessor.AccessRevokedCode), (run.Status, run.ErrorCode));
    }

    [Fact]
    public async Task Lost_lease_discards_the_step_for_the_next_worker()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "@Dev hello");
        var gate = fixture.Provider.Gate("Partial", " rest");
        using var monitor = new AgentGroupRunMonitor();

        var processing = fixture.ProcessInBackgroundAsync(sent.Run!.Id, monitor);
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        monitor.MarkLeaseLost();
        await processing.WaitAsync(TimeSpan.FromSeconds(10));

        await using var db = fixture.NewDb();
        var run = await db.AgentGroupRun.SingleAsync();
        Assert.Equal((AgentGroupRunStatus.Running, Fixture.Owner, 0), (run.Status, run.LeaseOwner, run.StepCount));
        Assert.Single(await db.AgentGroupMessage.ToArrayAsync());
        Assert.Empty(await db.AiUsageRecord.ToArrayAsync());
    }

    [Fact]
    public async Task Provider_conversation_rotates_with_a_recap_and_old_one_is_deleted()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "First question");
        fixture.Provider.Reply(Finish("First answer."));
        await fixture.ProcessAsync(sent.Run!.Id);
        await using (var db = fixture.NewDb())
        {
            (await db.AgentGroupParticipant.SingleAsync()).CallCount = AgentGroupRunProcessor.RotateAfterCalls;
            await db.SaveChangesAsync();
        }

        var next = await fixture.SendAsync(group.Id, "Second question", conversationId: sent.Conversation.Id);
        fixture.Provider.Reply(Finish("Second answer."));
        await fixture.ProcessAsync(next.Run!.Id);

        var request = fixture.Provider.Requests[1];
        Assert.Null(request.ProviderConversationId);
        Assert.Contains("First question", request.Message);
        Assert.Contains("First answer.", request.Message);
        Assert.Contains("Second question", request.Message);
        Assert.Equal(["conv-1"], fixture.Cleanup.DeletedConversations);
        await using var after = fixture.NewDb();
        var participant = await after.AgentGroupParticipant.SingleAsync();
        Assert.Equal(("conv-2", 1, 3L), (participant.ProviderConversationId, participant.CallCount, participant.LastSeenSequence));
    }

    [Fact]
    public async Task Deleting_a_group_stops_runs_hides_history_and_cleans_provider_conversations()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Hello");
        fixture.Provider.Reply(Finish("Hi."));
        await fixture.ProcessAsync(sent.Run!.Id);
        var queued = await fixture.SendAsync(group.Id, "Again", conversationId: sent.Conversation.Id);

        var deleted = await fixture.Groups().DeleteAsync(fixture.TenantId, fixture.UserId, group.Id, default);
        var get = await fixture.Groups().GetAsync(fixture.TenantId, fixture.UserId, group.Id, default);
        var list = await fixture.Groups().ListAsync(fixture.TenantId, fixture.UserId, default);

        Assert.True(deleted.IsSuccess);
        Assert.Equal(AgentGroupErrors.NotFound, get.Error);
        Assert.Empty(list.Value!);
        Assert.Equal(["conv-1"], fixture.Cleanup.DeletedConversations);
        await using var db = fixture.NewDb();
        Assert.Equal(AgentGroupRunStatus.Stopped, (await db.AgentGroupRun.SingleAsync(run => run.Id == queued.Run!.Id)).Status);
        Assert.Empty(await db.AgentGroupConversation.ToArrayAsync());
        Assert.NotNull((await db.AgentGroupConversation.IgnoreQueryFilters().SingleAsync()).DeletedAt);
        Assert.True(await new AgentRepository(db).HasRetainedHistoryAsync(fixture.Dev.Id, fixture.TenantId, default));
    }

    [Fact]
    public async Task Group_membership_retains_agent_history()
    {
        using var fixture = new Fixture();
        await fixture.CreateGroupAsync(members: [fixture.Pm, fixture.Dev]);

        await using var db = fixture.NewDb();
        var agents = new AgentRepository(db);
        Assert.True(await agents.HasRetainedHistoryAsync(fixture.Dev.Id, fixture.TenantId, default));
        Assert.False(await agents.HasRetainedHistoryAsync(fixture.Qa.Id, fixture.TenantId, default));
    }

    [Fact]
    public async Task Update_replaces_members_and_conversation_can_be_archived()
    {
        using var fixture = new Fixture();
        var group = await fixture.CreateGroupAsync();
        var sent = await fixture.SendAsync(group.Id, "Hello");

        var updated = await fixture.Groups().UpdateAsync(fixture.TenantId, fixture.UserId, group.Id,
            new("Renamed", "New purpose", fixture.Qa.Id, [new(fixture.Qa.Id), new(fixture.Pm.Id)]), default);
        var archived = await fixture.Conversations().UpdateConversationAsync(fixture.TenantId, fixture.UserId, group.Id,
            sent.Conversation.Id, new("Archived topic", AgentChatSessionStatus.Archived), default);
        var blocked = await fixture.TrySendAsync(group.Id, "More", false, sent.Conversation.Id);

        Assert.Equal(("Renamed", fixture.Qa.Id), (updated.Value!.Name, updated.Value.CoordinatorAgentId));
        Assert.Equal([fixture.Qa.Id, fixture.Pm.Id], updated.Value.Members.Select(member => member.AgentId));
        Assert.True(updated.Value.Members[0].IsCoordinator);
        Assert.Equal(AgentChatSessionStatus.Archived, archived.Value!.Status);
        Assert.Equal(AgentGroupErrors.ConversationReadOnly, blocked.Error);
        await using var db = fixture.NewDb();
        Assert.Equal(2, await db.AgentGroupMember.CountAsync());
    }

    [Fact]
    public void Transcript_keeps_newest_messages_within_budget_and_skips_own_and_error_messages()
    {
        var actor = Guid.NewGuid();
        var coordinator = Guid.NewGuid();
        var names = new Dictionary<Guid, string> { [actor] = "Dev", [coordinator] = "PM" };
        var messages = Enumerable.Range(1, 10).Select(index => new AgentGroupMessageEntity
        {
            Sequence = index,
            Sender = AgentGroupMessageSender.User,
            Content = new string('x', 4_500) + index
        }).ToList();
        messages.Add(new() { Sequence = 11, Sender = AgentGroupMessageSender.Agent, AgentId = actor, AgentName = "Dev", Content = "mine" });
        messages.Add(new() { Sequence = 12, Sender = AgentGroupMessageSender.System, Kind = AgentGroupMessageKind.Error, Content = "oops" });
        messages.Add(new()
        {
            Sequence = 13,
            Sender = AgentGroupMessageSender.Agent,
            AgentId = coordinator,
            AgentName = "PM",
            Kind = AgentGroupMessageKind.Assignment,
            TargetAgentId = actor,
            Content = "Do it"
        });

        var transcript = AgentGroupPrompts.Transcript(messages, actor, 10, 0, coordinator, names);

        Assert.True(transcript.HasOmissions);
        Assert.Equal(13, transcript.LastSequence);
        Assert.StartsWith("[Earlier messages were omitted", transcript.Text);
        Assert.True(transcript.Text.Length <= AgentGroupPrompts.TranscriptCharLimit + 200);
        Assert.DoesNotContain("mine", transcript.Text);
        Assert.DoesNotContain("oops", transcript.Text);
        Assert.Contains("[#13] PM (coordinator) assigned a task to Dev: Do it", transcript.Text);
        Assert.Contains(" […truncated]", transcript.Text);
        Assert.DoesNotContain("[#1] ", transcript.Text);
        Assert.Contains("[#10] ", transcript.Text);
    }

    [Theory]
    [InlineData("```json\n{\"action\":\"assign\",\"member\":\"m2\",\"task\":\"Do it\"}\n```", "Assign", 1)]
    [InlineData("{\"Action\":\"assign\",\"member\":\"@qa\",\"task\":\"Test it\"}", "Assign", 2)]
    [InlineData("{\"action\":\"ask-user\",\"message\":\"Which one?\"}", "AskUser", -1)]
    [InlineData("Sure: {\"action\":\"finish\",\"message\":\"Done\"}", "Finish", -1)]
    [InlineData("{\"action\":\"assign\",\"member\":\"m1\",\"task\":\"Self\"}", null, -1)]
    [InlineData("{\"action\":\"assign\",\"member\":\"m9\",\"task\":\"Nobody\"}", null, -1)]
    [InlineData("{\"action\":\"assign\",\"member\":\"m2\",\"task\":\" \"}", null, -1)]
    [InlineData("{\"action\":\"finish\",\"message\":5}", null, -1)]
    [InlineData("{\"action\":\"delegate\",\"message\":\"x\"}", null, -1)]
    [InlineData("not json {", null, -1)]
    [InlineData("{\"action\":\"wait\"}", "Wait", -1)]
    [InlineData("{\"action\":\"discuss\",\"members\":[\"PM\"],\"message\":\"Views?\"}", null, -1)]
    [InlineData("{\"action\":\"discuss\",\"members\":[\"Dev\",\"Nobody\"],\"message\":\"Views?\"}", null, -1)]
    [InlineData("{\"action\":\"discuss\",\"members\":[\"Dev\"]}", null, -1)]
    [InlineData("{\"action\":\"discuss\",\"members\":\"Dev\",\"message\":\"Views?\"}", null, -1)]
    public void Coordinator_action_parsing_is_strict(string text, string? kind, int memberIndex)
    {
        var members = new[] { "PM", "Dev", "QA" }.Select((name, index) => new AgentGroupMemberEntity
        {
            AgentId = Guid.NewGuid(),
            SortOrder = index,
            Agent = new AgentEntity { Name = name }
        }).ToArray();

        var parsed = AgentGroupPrompts.TryParseAction(text, members, members[0].AgentId, out var action);

        Assert.Equal(kind is not null, parsed);
        Assert.Equal(kind, action?.Kind.ToString());
        Assert.Equal(memberIndex < 0 ? null : members[memberIndex].AgentId, action?.MemberId);
    }

    [Fact]
    public void Discussion_parsing_keeps_speaker_order_and_drops_the_coordinator_and_repeats()
    {
        var members = new[] { "PM", "Dev", "QA" }.Select((name, index) => new AgentGroupMemberEntity
        {
            AgentId = Guid.NewGuid(),
            SortOrder = index,
            Agent = new AgentEntity { Name = name }
        }).ToArray();

        Assert.True(AgentGroupPrompts.TryParseAction(
            "{\"action\":\"discuss\",\"members\":[\"qa\",\"PM\",\"m2\",\"@QA\"],\"message\":\" Views? \"}",
            members, members[0].AgentId, out var action));

        Assert.Equal((AgentGroupActionKind.Discuss, "Views?"), (action!.Kind, action.Text));
        Assert.Equal([members[2].AgentId, members[1].AgentId], action.MemberIds!);
    }

    [Fact]
    public void Duplicate_member_names_get_numbered_labels_and_a_bare_name_is_ambiguous()
    {
        var members = new[] { "PM", "Dev", "dev" }.Select((name, index) => new AgentGroupMemberEntity
        {
            AgentId = Guid.NewGuid(),
            SortOrder = index,
            Agent = new AgentEntity { Name = name }
        }).ToArray();
        var group = new AgentGroupEntity { Name = "Team", CoordinatorAgentId = members[0].AgentId };

        var instructions = AgentGroupPrompts.CoordinatorInstructions(group, members, null, new Dictionary<Guid, int>());

        Assert.Contains("- PM (you) — role:", instructions);
        Assert.Contains("- Dev #2 — role:", instructions);
        Assert.Contains("- dev #3 — role:", instructions);
        Assert.True(AgentGroupPrompts.TryParseAction("{\"action\":\"assign\",\"member\":\"dev #3\",\"task\":\"Go\"}",
            members, members[0].AgentId, out var action));
        Assert.Equal(members[2].AgentId, action!.MemberId);
        Assert.False(AgentGroupPrompts.TryParseAction("{\"action\":\"assign\",\"member\":\"Dev\",\"task\":\"Go\"}",
            members, members[0].AgentId, out _));
    }

    [Fact]
    public void Coordinator_knows_which_members_read_records_and_files()
    {
        AgentEntity Agent(string name, Guid? packId, params string[] functions) => new()
        {
            Name = name,
            Ontologies = packId is Guid chosen ? [new AgentOntologyPackEntity { PackId = chosen }] : [],
            OntologyFunctions = functions.Select(function => new AgentOntologyFunctionEntity { FunctionApiName = function }).ToList()
        };
        var agents = new[]
        {
            Agent("PM", null),
            Agent("Analyst", Guid.NewGuid(), OntologyFunctionApiNames.ObjectsQuery, OntologyFunctionApiNames.ActionsPropose),
            Agent("Reader", null, OntologyFunctionApiNames.FilesAnalyze),
            // objects.query without a pack offers nothing to read.
            Agent("Writer", null, OntologyFunctionApiNames.ObjectsQuery),
            Agent("Scout", null, OntologyFunctionApiNames.WebSearch)
        };
        var members = agents.Select((agent, index) => new AgentGroupMemberEntity
        {
            AgentId = Guid.NewGuid(),
            SortOrder = index,
            Agent = agent
        }).ToArray();
        var group = new AgentGroupEntity { Name = "Team", CoordinatorAgentId = members[0].AgentId };

        var instructions = AgentGroupPrompts.CoordinatorInstructions(group, members, null, new Dictionary<Guid, int>());
        var lines = instructions.Split('\n');

        var analyst = lines.Single(line => line.StartsWith("- Analyst", StringComparison.Ordinal));
        Assert.Contains("business records", analyst);
        Assert.Contains("propose changes", analyst);
        Assert.Contains("files attached", lines.Single(line => line.StartsWith("- Reader", StringComparison.Ordinal)));
        Assert.DoesNotContain(" Can ", lines.Single(line => line.StartsWith("- Writer", StringComparison.Ordinal)));
        Assert.DoesNotContain("read live data", instructions);
        Assert.Contains("search the public web", lines.Single(line => line.StartsWith("- Scout", StringComparison.Ordinal)));
        Assert.Contains("Only members listed as able to search the web", instructions);
        Assert.DoesNotContain("can browse the internet", instructions);
    }

    [Fact]
    public void Assignment_key_ignores_case_and_spacing_but_not_member()
    {
        var member = Guid.NewGuid();

        Assert.Equal(AgentGroupPrompts.AssignmentKey(member, "Write  the API"),
            AgentGroupPrompts.AssignmentKey(member, " write the api "));
        Assert.NotEqual(AgentGroupPrompts.AssignmentKey(member, "Write the API"),
            AgentGroupPrompts.AssignmentKey(Guid.NewGuid(), "Write the API"));
        Assert.True(AgentGroupPrompts.AssignmentKey(member, new string('a', 9_000)).Length <= 65);
    }

    internal sealed class Fixture : IDisposable
    {
        public const string Owner = "test-worker";
        private readonly DbContextOptions<CoreTestDbContext> options = new DbContextOptionsBuilder<CoreTestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        private readonly ConcurrentBag<CoreTestDbContext> contexts = [];

        public Guid TenantId { get; } = Guid.NewGuid();
        public Guid UserId { get; } = Guid.NewGuid();
        public AgentEntity Pm { get; }
        public AgentEntity Dev { get; }
        public AgentEntity Qa { get; }
        public AccessProxy Access { get; }
        public MembershipProxy Membership { get; }
        private readonly Lumora.Core.Application.Features.Tenants.Interfaces.ITenantMembershipService membership =
            DispatchProxy.Create<Lumora.Core.Application.Features.Tenants.Interfaces.ITenantMembershipService, MembershipProxy>();
        public ScriptedProvider Provider { get; } = new();
        public KnowledgeHits Search { get; } = new();
        public RecordingCleanup Cleanup { get; } = new();
        public RecordingSignal Signal { get; } = new();
        public MemoryAttachmentStorage Storage { get; } = new();
        private readonly IAgentAccessService access = DispatchProxy.Create<IAgentAccessService, AccessProxy>();

        public Fixture()
        {
            Access = (AccessProxy)(object)access;
            Membership = (MembershipProxy)(object)membership;
            using var db = NewDb();
            Pm = AddAgent(db, "PM", "Coordinates work");
            Dev = AddAgent(db, "Dev", "Writes code");
            Qa = AddAgent(db, "QA", "Tests features");
            db.SaveChanges();
        }

        public CoreTestDbContext NewDb()
        {
            var db = new GroupTestDb(options);
            contexts.Add(db);
            return db;
        }

        public AgentGroupService Groups()
        {
            var db = NewDb();
            return new(new AgentGroupRepository(db), Attachments(db), access, Cleanup,
                new SaveAgentGroupRequestValidator(), NullLogger<AgentGroupService>.Instance);
        }

        public AgentGroupConversationService Conversations()
        {
            var db = NewDb();
            return new(new AgentGroupRepository(db), Attachments(db), access, Cleanup,
                new SendAgentGroupMessageRequestValidator(), Signal, new AgentRunRepository(db),
                NullLogger<AgentGroupConversationService>.Instance);
        }

        /// <summary>Shares the caller's context so attached files are saved with the message, as in a request scope.</summary>
        public AgentGroupAttachmentService Attachments(CoreTestDbContext? db = null)
        {
            db ??= NewDb();
            return new(new AgentGroupAttachmentRepository(db), Storage, TestFiles.Service(db, Storage),
                new UnitOfWork(db), NullLogger<AgentGroupAttachmentService>.Instance);
        }

        public async Task<AgentGroupResponse> CreateGroupAsync(string name = "Product team", AgentEntity[]? members = null)
        {
            members ??= [Pm, Dev, Qa];
            var result = await Groups().CreateAsync(TenantId, UserId, new(name, "Ship features", members[0].Id,
                members.Select(member => new AgentGroupMemberRequest(member.Id)).ToArray()),
                default);
            Assert.True(result.IsSuccess, result.Error?.Message);
            return result.Value!;
        }

        public async Task<SendAgentGroupMessageResponse> SendAsync(Guid groupId, string message, Guid? target = null,
            Guid? conversationId = null)
        {
            var result = await TrySendAsync(groupId, message, true, conversationId, target);
            return result.Value!;
        }

        public async Task<Result<SendAgentGroupMessageResponse>> TrySendAsync(Guid groupId, string message, bool expectSuccess,
            Guid? conversationId = null, Guid? target = null, IReadOnlyList<Guid>? attachmentIds = null)
        {
            var result = await Conversations().SendAsync(TenantId, UserId, groupId,
                new(conversationId, message, Guid.NewGuid(), target, attachmentIds), default);
            Assert.Equal(expectSuccess, result.IsSuccess);
            return result;
        }

        public async Task ProcessAsync(Guid runId, AgentGroupRunMonitor? monitor = null)
        {
            await using (var db = NewDb())
            {
                var run = await db.AgentGroupRun.SingleAsync(item => item.Id == runId);
                Assert.Equal(AgentGroupRunStatus.Queued, run.Status);
                run.Status = AgentGroupRunStatus.Running;
                run.LeaseOwner = Owner;
                run.LeaseExpiresAt = DateTime.UtcNow.AddMinutes(1);
                await db.SaveChangesAsync();
            }
            using var owned = monitor is null ? new AgentGroupRunMonitor() : null;
            var processorDb = NewDb();
            var options = Options.Create(new AgentRuntimeOptions());
            var registry = new OntologyFunctionRegistry(
                [
                    new KnowledgeSearchFunction(new AgentProviderBindingRepository(processorDb),
                        new AgentKnowledgeFileRepository(processorDb), Search, options),
                    new ObjectsQueryFunction(OntologyTestServices.Objects(processorDb))
                ],
                options, NullLogger<OntologyFunctionRegistry>.Instance);
            var processor = new AgentGroupRunProcessor(new AgentGroupRepository(processorDb),
                Provider, Cleanup, new AiUsagePricing(new PricingOptions()), Storage,
                new AgentRunLoop(Provider, registry, options), registry, OntologyTestServices.Context(processorDb),
                new AgentRunRepository(processorDb),
                new DelegatedPrincipalService(membership, ManagementLifecycleTests.Stub<Lumora.Core.Application.Services.IUserAccessService>(
                    (_, _) => Task.FromResult(new Lumora.Core.Application.DTOs.UserAccessResponse([], []))), access),
                NullLogger<AgentGroupRunProcessor>.Instance);
            await processor.ProcessAsync(runId, Owner, monitor ?? owned!, default);
        }

        public Task ProcessInBackgroundAsync(Guid runId, AgentGroupRunMonitor? monitor = null) =>
            Task.Run(() => ProcessAsync(runId, monitor));

        public async Task AddKnowledgeFileAsync(Guid agentId, KnowledgeFileStatus status)
        {
            await using var db = NewDb();
            db.Add(new AgentKnowledgeFileEntity
            {
                TenantId = TenantId,
                AgentId = agentId,
                UploadedByUserId = UserId,
                FileName = "notes.md",
                Status = status
            });
            await db.SaveChangesAsync();
        }

        public async Task UpdateAgentAsync(Guid agentId, Action<AgentEntity> update)
        {
            await using var db = NewDb();
            update(await db.Agent.SingleAsync(agent => agent.Id == agentId));
            await db.SaveChangesAsync();
        }

        private AgentEntity AddAgent(CoreTestDbContext db, string name, string description)
        {
            var agent = new AgentEntity
            {
                TenantId = TenantId,
                Name = name,
                Description = description,
                Instructions = $"You are {name}.",
                Status = AgentStatus.Ready
            };
            var model = new AiModelDeploymentEntity
            {
                Type = AiModelType.Chat,
                DeploymentName = $"model-{name}",
                DisplayName = name,
                ModelName = "gpt"
            };
            agent.DeploymentModels.Add(new AgentDeploymentModelEntity
            {
                AgentId = agent.Id,
                TenantId = TenantId,
                AiModelDeploymentId = model.Id,
                AiModelDeployment = model,
                IsDefault = true
            });
            db.Add(agent);
            db.Add(new AgentProviderBindingEntity
            {
                AgentId = agent.Id,
                TenantId = TenantId,
                Provider = AgentProviderNames.MicrosoftFoundry,
                ProviderVectorStoreId = $"vs-{name}",
                ModelDeploymentName = model.DeploymentName,
                RuntimeType = AgentRuntimeType.Prompt,
                InteractionMode = AgentInteractionMode.Text,
                IsActive = true,
                Status = AgentProviderBindingStatus.Ready
            });
            return agent;
        }

        public void Dispose()
        {
            foreach (var context in contexts)
                context.Dispose();
        }
    }

    public class AccessProxy : DispatchProxy
    {
        public HashSet<Guid> Denied { get; } = [];

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name is not ("AuthorizeAsync" or "AuthorizeWithPermissionsAsync")) throw new NotSupportedException(method?.Name);
            var agentId = (Guid)args![2]!;
            return Task.FromResult<AppError?>(Denied.Contains(agentId) ? AgentGroupErrors.NotFound : null);
        }
    }

    // The starter's tenant membership: active for the first ActiveChecks checks, then removed.
    public class MembershipProxy : DispatchProxy
    {
        public int ActiveChecks { get; set; } = int.MaxValue;
        public int Checks { get; private set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name != nameof(Lumora.Core.Application.Features.Tenants.Interfaces.ITenantMembershipService.IsActiveMemberAsync))
                throw new NotSupportedException(method?.Name);
            return Task.FromResult(Checks++ < ActiveChecks);
        }
    }

    private sealed record ScriptStep(string Text, bool Fail = false, string? Partial = null, GroupGate? Gate = null,
        bool? WrapCancellation = null, IReadOnlyList<AgentChatToolCall>? ToolCalls = null);

    // Knowledge search results by provider file; every query gets all of them.
    public sealed class KnowledgeHits : IKnowledgeSearchService
    {
        public List<KnowledgeSearchHit> Hits { get; } = [];
        public List<string> Queries { get; } = [];

        public Task<Result<IReadOnlyList<KnowledgeSearchHit>>> SearchAsync(
            string vectorStoreId, string query, int maxResults, CancellationToken cancellationToken)
        {
            Queries.Add(query);
            return Task.FromResult(Result<IReadOnlyList<KnowledgeSearchHit>>.Success(Hits.ToArray()));
        }
    }

    public sealed class GroupGate
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class ScriptedProvider : IAgentChatProviderService
    {
        private readonly ConcurrentQueue<ScriptStep> steps = new();
        private int conversations;

        public List<AgentChatProviderRequest> Requests { get; } = [];

        public void Reply(string text) => steps.Enqueue(new(text));

        public void Fail() => steps.Enqueue(new("", Fail: true));

        // A turn that only calls a function; the next scripted step answers the continuation.
        public void CallFunction(string callId, string name, string arguments) =>
            steps.Enqueue(new("", ToolCalls: [new AgentChatToolCall(callId, name, arguments)]));

        public GroupGate Gate(string partial, string rest)
        {
            var gate = new GroupGate();
            steps.Enqueue(new(rest, Partial: partial, Gate: gate));
            return gate;
        }

        /// <summary>Waits until cancelled, then fails like Foundry does when Azure.Identity wraps the cancellation.</summary>
        public GroupGate FailOnCancel(bool throwWrapped)
        {
            var gate = new GroupGate();
            steps.Enqueue(new("", Gate: gate, WrapCancellation: throwWrapped));
            return gate;
        }

        public Task<Result<AgentChatProviderResult>> SendMessageAsync(
            AgentChatProviderRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public async IAsyncEnumerable<AgentChatProviderStreamEvent> StreamMessageAsync(
            AgentChatProviderRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            lock (Requests) Requests.Add(request);
            if (!steps.TryDequeue(out var step)) throw new InvalidOperationException("Unexpected provider call.");
            yield return new(ProviderConversationId: request.ProviderConversationId ??
                $"conv-{Interlocked.Increment(ref conversations)}", IsStarted: true);
            if (step.Fail)
            {
                yield return new(Error: "ProviderUnavailable");
                yield break;
            }
            if (step.WrapCancellation is bool throwWrapped)
            {
                step.Gate!.Started.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
                if (throwWrapped) throw new InvalidOperationException("Setup failed.", new TaskCanceledException());
                yield return new(Error: "Foundry chat setup failed.");
                yield break;
            }
            if (step.Gate is not null)
            {
                yield return new(Text: step.Partial);
                step.Gate.Started.TrySetResult();
                await step.Gate.Release.Task.WaitAsync(cancellationToken);
            }
            if (step.ToolCalls is not null)
            {
                yield return new(IsCompleted: true, InputTokenCount: 10, OutputTokenCount: 5, ToolCalls: step.ToolCalls);
                yield break;
            }
            yield return new(Text: step.Text);
            yield return new(IsCompleted: true, InputTokenCount: 10, OutputTokenCount: 5);
        }
    }

    public sealed class RecordingCleanup : IAgentProviderResourceCleanupService
    {
        public List<string> DeletedConversations { get; } = [];

        public Task<bool> DeleteConversationAsync(string providerConversationId, CancellationToken cancellationToken)
        {
            lock (DeletedConversations) DeletedConversations.Add(providerConversationId);
            return Task.FromResult(true);
        }

        public Task<bool> DeleteFileAsync(string providerFileId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> DeleteVectorStoreAsync(string vectorStoreId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<bool> RemoveKnowledgeFileAsync(string vectorStoreId, string providerFileId, bool deleteFile, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    // The same private container serves direct uploads and Files releases, so one fake records both.
    public sealed class MemoryAttachmentStorage : IChatAttachmentStorage, IPrivateBlobStorageService
    {
        public const string ETag = "etag";
        public ConcurrentDictionary<string, (byte[] Bytes, string Type)> Blobs { get; } = new();
        public ConcurrentBag<string> Deleted { get; } = [];
        public HashSet<string> Unreadable { get; } = [];
        public bool FailCleanup { get; set; }

        public string CreateUploadUrl(string blobName, DateTimeOffset expiresAt) =>
            "https://storage.example.test/private/upload?sp=c";

        public string CreateReadUrl(string blobName, string fileName, string contentType, DateTimeOffset expiresAt) =>
            $"https://storage.example.test/private/{blobName}?sp=r&se={expiresAt:O}&rsct={Uri.EscapeDataString(contentType)}";

        public Task<ChatBlobProperties?> InspectAsync(string blobName, CancellationToken cancellationToken) =>
            Task.FromResult(Blobs.TryGetValue(blobName, out var blob)
                ? new ChatBlobProperties(blob.Bytes.Length, blob.Type, ETag) : null);

        public Task<byte[]> ReadAsync(string blobName, string etag, long maxBytes, CancellationToken cancellationToken)
        {
            Assert.Equal(ETag, etag);
            if (Unreadable.Contains(blobName)) throw new ChatAttachmentStorageException();
            Assert.True(Blobs[blobName].Bytes.Length <= maxBytes);
            return Task.FromResult(Blobs[blobName].Bytes);
        }

        public Task DeleteAsync(string blobName, CancellationToken cancellationToken)
        {
            if (FailCleanup) throw new ChatAttachmentStorageException();
            Blobs.TryRemove(blobName, out _);
            Deleted.Add(blobName);
            return Task.CompletedTask;
        }

        public async Task<BlobUploadResult> UploadAsync(Stream content, string blobName, string contentType, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            Blobs[blobName] = (buffer.ToArray(), contentType);
            return new BlobUploadResult("private", blobName, buffer.Length, ETag);
        }

        public Task<Stream> DownloadAsync(string containerName, string blobName, CancellationToken cancellationToken) =>
            Task.FromResult<Stream>(new MemoryStream(Blobs[blobName].Bytes));

        public Task DeleteIfExistsAsync(string blobName, CancellationToken cancellationToken) => DeleteAsync(blobName, cancellationToken);

        // Tags per blob as last set, kept after deletion so a test can see what was released.
        public ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> Tags { get; } = new();
        public bool RefuseTags { get; set; }

        public Task SetTagsAsync(string blobName, IReadOnlyDictionary<string, string> tags, CancellationToken cancellationToken)
        {
            if (RefuseTags || !Blobs.ContainsKey(blobName)) throw new InvalidOperationException("synthetic: tags refused");
            Tags[blobName] = new Dictionary<string, string>(tags);
            return Task.CompletedTask;
        }
    }

    public sealed class RecordingSignal : IAgentGroupRunSignal
    {
        private int count;
        public int Count => count;
        public void Notify() => Interlocked.Increment(ref count);
    }

    private sealed class PricingOptions : IOptionsSnapshot<AiUsagePricingOptions>
    {
        public AiUsagePricingOptions Value { get; } = new();
        public AiUsagePricingOptions Get(string? name) => Value;
    }

    /// <summary>
    /// InMemory has no PostgreSQL xmin or transactions, so conversations get a manually bumped concurrency token that is
    /// checked before writing, matching the rollback-and-retry behavior the sequence allocation relies on.
    /// </summary>
    private sealed class GroupTestDb(DbContextOptions<CoreTestDbContext> options) : CoreTestDbContext(options)
    {
        protected override void ConfigureConventions(ModelConfigurationBuilder builder) =>
            builder.Properties<JsonDocument>().HaveConversion<JsonDocumentConverter>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AgentGroupConversationEntity>().Property<uint>("Version")
                .ValueGeneratedNever().IsConcurrencyToken();
        }

        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            foreach (var entry in ChangeTracker.Entries<AgentGroupConversationEntity>()
                         .Where(entry => entry.State == EntityState.Modified).ToArray())
            {
                var version = entry.Property<uint>("Version");
                var stored = await AgentGroupConversation.IgnoreQueryFilters().AsNoTracking()
                    .Where(conversation => conversation.Id == entry.Entity.Id)
                    .Select(conversation => EF.Property<uint>(conversation, "Version"))
                    .SingleAsync(cancellationToken);
                // InMemory writes are not transactional, so reject a stale save before any row is written.
                if (stored != version.OriginalValue) throw new DbUpdateConcurrencyException("Conversation changed.");
                version.CurrentValue = version.OriginalValue + 1;
            }
            return await base.SaveChangesAsync(cancellationToken);
        }
    }

    private sealed class JsonDocumentConverter() : ValueConverter<JsonDocument, string>(
        value => value.RootElement.GetRawText(),
        value => JsonDocument.Parse(value, new JsonDocumentOptions()));
}
