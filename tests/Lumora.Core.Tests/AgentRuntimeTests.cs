using Lumora.Core.Infrastructure.Persistence;
using System.Text.Json;
using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.AI.Platform.Abstractions.Tools;
using Lumora.AI.Platform.Testing;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Features.Agents.Services;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

public sealed partial class AgentRuntimeTests
{
    private const string Conversation = "conv-1";

    private static AiToolCall Search(string id, string query) =>
        new(id, "knowledge_search", JsonSerializer.Serialize(new { query }));

    [Fact]
    public async Task An_agent_without_knowledge_gets_no_function_tools_and_one_model_call()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false,
            ScriptedChatRuntime.TextTurn(Conversation, "Hello."));

        var events = await runtime.StreamAsync();

        Assert.Equal([AgentChatStreamEventType.Started, AgentChatStreamEventType.Delta, AgentChatStreamEventType.Completed],
            events.Select(item => item.Type));
        var request = Assert.Single(runtime.Provider.Requests);
        Assert.Null(request.Tools);
        // Only the provider's code interpreter (file analysis creating files) is on; the author's text comes first.
        Assert.StartsWith(runtime.Instructions, request.Instructions);
        Assert.Contains("## Creating files", request.Instructions);
        var run = await runtime.StoredRunAsync();
        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Equal(1, run.ModelCallCount);
        Assert.Empty(run.Steps);
        Assert.Equal(events[0].RunId, run.Id);
        Assert.Equal(events[^1].AssistantMessageId, run.AssistantMessageId);
    }

    [Fact]
    public async Task An_agent_with_an_ontology_pack_receives_its_summary_and_spec_and_the_run_records_the_version()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false,
            ScriptedChatRuntime.TextTurn(Conversation, "Director Sato approves it.", 40, 6),
            ScriptedChatRuntime.TextTurn(Conversation, "Still Director Sato.", 40, 6));
        var admin = Guid.NewGuid();
        var packs = new OntologyPackCommandService(new OntologyPackRepository(runtime.Db),
            OntologyTestServices.Access(runtime.Db, admin, Permissions.Ontology.Create), new OntologyServiceTests.FunctionCatalog(),
            new NoAudit(), NullLogger<OntologyPackCommandService>.Instance, new OntologyTestServices.NoSourceIndexer());
        var imported = (await packs.ImportAsync(runtime.Agent.TenantId, admin,
            new(OntologyLanguageTests.ExampleFile()), default)).Value!;
        Assert.True((await packs.PublishAsync(runtime.Agent.TenantId, admin, imported.PackId, imported.VersionId, default)).IsSuccess);
        OntologyTestServices.Use(runtime.Agent, imported.PackId);
        await runtime.Db.SaveChangesAsync();

        var result = await runtime.Command.SendMessageAsync(runtime.Send(), default);

        Assert.True(result.IsSuccess);
        var instructions = Assert.Single(runtime.Provider.Requests).Instructions!;
        Assert.StartsWith(runtime.Instructions, instructions);
        Assert.Contains("## LumoraOntology pack", instructions);
        Assert.Contains("Estimates_Demo \"Estimate management\", version 1", instructions);
        Assert.Contains("The Kanto region director is Director Sato", instructions);
        var run = await runtime.Db.AgentRun.SingleAsync();
        Assert.Equal([imported.VersionId], run.OntologyPackVersionIds);

        // Following "latest published": a newer published version is used by the next reply.
        var second = (await packs.CreateDraftAsync(runtime.Agent.TenantId, admin, imported.PackId, default)).Value!;
        Assert.True((await packs.UpdateDraftAsync(runtime.Agent.TenantId, admin, imported.PackId, second.Id,
            new("Estimates above 500 million JPY are approved by Director Sato.", null), default)).IsSuccess);
        Assert.True((await packs.PublishAsync(runtime.Agent.TenantId, admin, imported.PackId, second.Id, default)).IsSuccess);
        await runtime.Command.SendMessageAsync(runtime.Send() with { SessionId = result.Value!.SessionId }, default);
        Assert.Contains("version 2", runtime.Provider.Requests[1].Instructions);
        Assert.Equal([second.Id], (await runtime.Db.AgentRun.OrderBy(item => item.StartedAt).LastAsync()).OntologyPackVersionIds);
    }

    [Fact]
    public async Task An_agent_reads_pack_objects_with_objects_query_and_cites_them()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false,
            ScriptedChatRuntime.ToolCallTurn(Conversation, [new AiToolCall("call_1", "objects_query", JsonSerializer.Serialize(new
            {
                objectType = "estimateProject",
                filters = new object[] { new { property = "officeCode", @operator = "eq", value = "TK1" }, new { property = "status", @operator = "in", value = new[] { "Won", "Lost" } } }
            }))], 20, 4),
            ScriptedChatRuntime.TextTurn(Conversation, "Tokyo 1 won 2 of 3 decided estimates [S1][S3].", 40, 9));
        // The invoking user owns the pack, so its data is readable for this run.
        var access = OntologyTestServices.Access(runtime.Db, runtime.UserId, Permissions.Ontology.Create);
        var packs = new OntologyPackCommandService(new OntologyPackRepository(runtime.Db), access, new OntologyServiceTests.FunctionCatalog(),
            new NoAudit(), NullLogger<OntologyPackCommandService>.Instance, new OntologyTestServices.NoSourceIndexer());
        var imported = (await packs.ImportAsync(runtime.Agent.TenantId, runtime.UserId, new(OntologyLanguageTests.ExampleFile()), default)).Value!;
        Assert.True((await packs.PublishAsync(runtime.Agent.TenantId, runtime.UserId, imported.PackId, imported.VersionId, default)).IsSuccess);
        var sources = new Lumora.Core.Application.Features.Ontology.Engine.OntologySourceService(new OntologyPackRepository(runtime.Db),
            new OntologySourceFileRepository(runtime.Db), new OntologyObjectRepository(runtime.Db), access,
            new OntologyEngineTests.MemoryBlobStorage(), new OntologyActionRepository(runtime.Db), TestFiles.Service(runtime.Db),
            OntologyTestServices.Callers(runtime.Db, access),
            NullLogger<Lumora.Core.Application.Features.Ontology.Engine.OntologySourceService>.Instance);
        Assert.True((await sources.UploadAsync(runtime.Agent.TenantId, runtime.UserId, imported.PackId, EstimatesWorkbook.FileName,
            EstimatesWorkbook.Create(), default)).IsSuccess);
        OntologyTestServices.Use(runtime.Agent, imported.PackId);
        await runtime.Db.SaveChangesAsync();

        var events = await runtime.StreamAsync();

        Assert.Contains(runtime.Provider.Requests[0].Tools!, tool => tool.Name == "objects_query");
        var started = events.Single(item => item.Type == AgentChatStreamEventType.ToolCallStarted);
        Assert.Equal("objects.query", started.FunctionName);
        Assert.Equal(AgentRunStepStatus.Succeeded, events.Single(item => item.Type == AgentChatStreamEventType.ToolCallCompleted).StepStatus);
        var result = Assert.Single(runtime.Provider.Requests[1].ToolResults!).Content;
        Assert.StartsWith("[S1] Estimate project P-101 · Bridge renewal:", result);
        Assert.EndsWith("Cite the objects you use as [S1], [S2], ... using the labels above.", result);
        Assert.Contains("knowledge passage or ontology object you use", runtime.Provider.Requests[0].Instructions!);
        var citations = events[^1].Citations!;
        Assert.Equal(3, citations.Count);
        Assert.All(citations, citation => Assert.Equal("Object", citation.Kind));
        Assert.Equal(("estimateProject", "P-103"), (citations[2].ObjectType, citations[2].ObjectKey));
        // History restores object citations from the stored run.
        var stored = await runtime.Db.AgentRun.SingleAsync();
        Assert.Contains("\"kind\":\"Object\"", stored.Citations!.RootElement.GetRawText());
    }

    [Fact]
    public async Task An_agent_proposes_an_action_that_changes_nothing_until_the_user_confirms_it()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false,
            ScriptedChatRuntime.ToolCallTurn(Conversation, [new AiToolCall("call_1", "actions_propose", JsonSerializer.Serialize(new
            {
                actionType = "submitEstimate",
                parameters = new { project = "P-301" }
            }))], 20, 4),
            ScriptedChatRuntime.TextTurn(Conversation, "I proposed submitting P-301; please confirm it.", 40, 9),
            ScriptedChatRuntime.TextTurn(Conversation, "It was submitted.", 40, 9));
        var packId = await PublishIndexedPackAsync(runtime);
        runtime.Agent.OntologyFunctions.Add(new AgentOntologyFunctionEntity
        {
            TenantId = runtime.Agent.TenantId,
            AgentId = runtime.Agent.Id,
            FunctionApiName = OntologyFunctionApiNames.ActionsPropose
        });
        await runtime.Db.SaveChangesAsync();

        var events = await runtime.StreamAsync();

        Assert.Contains(runtime.Provider.Requests[0].Tools!, tool => tool.Name == "actions_propose");
        Assert.Contains("Parameters: project: estimateProject key", runtime.Provider.Requests[0].Instructions!);
        var proposed = events.Single(item => item.Type == AgentChatStreamEventType.ActionProposed).ActionProposal!;
        Assert.Equal(("Submit estimate: P-301 · School gym", OntologyActionProposalStatus.Pending, true),
            (proposed.Summary, proposed.Status, proposed.CanConfirm));
        Assert.Contains("Nothing has changed yet", Assert.Single(runtime.Provider.Requests[1].ToolResults!).Content);
        var project = await runtime.Db.OntologyObject.AsNoTracking().SingleAsync(item => item.PackId == packId && item.PrimaryKey == "P-301");
        Assert.Equal("Draft", project.Properties.RootElement.GetProperty("status").GetString());

        var sessionId = events[0].SessionId!.Value;
        var confirmed = await OntologyTestServices.Actions(runtime.Db).ConfirmAsync(runtime.Agent.TenantId, runtime.UserId, proposed.Id, default);
        Assert.True(confirmed.IsSuccess, confirmed.Error?.Message);
        runtime.Db.ChangeTracker.Clear();
        var history = await runtime.Query.ListMessagesAsync(runtime.Agent.TenantId, runtime.UserId, runtime.Agent.Id, sessionId, null, 20, default);
        var restored = Assert.Single(history.Value!.Items.Single(item => item.Role == AgentChatMessageRole.Assistant).ActionProposals!);
        Assert.Equal((proposed.Id, OntologyActionProposalStatus.Applied), (restored.Id, restored.Status));

        await runtime.Command.SendMessageAsync(runtime.Send() with { SessionId = sessionId }, default);
        Assert.Contains("Submit estimate: P-301 · School gym: Applied", runtime.Provider.Requests[^1].Instructions!);
    }

    [Fact]
    public async Task A_reply_that_fails_after_proposing_cancels_its_proposals()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false,
            ScriptedChatRuntime.ToolCallTurn(Conversation, [new AiToolCall("call_1", "actions_propose", JsonSerializer.Serialize(new
            {
                actionType = "submitEstimate",
                parameters = new { project = "P-301" }
            }))], 20, 4),
            [new(ProviderConversationId: Conversation, IsStarted: true), new(ProviderConversationId: Conversation, Error: "ProviderUnavailable")]);
        await PublishIndexedPackAsync(runtime);
        runtime.Agent.OntologyFunctions.Add(new AgentOntologyFunctionEntity
        {
            TenantId = runtime.Agent.TenantId,
            AgentId = runtime.Agent.Id,
            FunctionApiName = OntologyFunctionApiNames.ActionsPropose
        });
        await runtime.Db.SaveChangesAsync();

        await Assert.ThrowsAnyAsync<Exception>(() => runtime.StreamAsync());

        runtime.Db.ChangeTracker.Clear();
        var proposal = await runtime.Db.OntologyActionProposal.AsNoTracking().SingleAsync();
        Assert.Equal(OntologyActionProposalStatus.Cancelled, proposal.Status);
        Assert.Equal(AgentRunStatus.Failed, (await runtime.Db.AgentRun.AsNoTracking().SingleAsync()).Status);
    }

    // The example pack, owned by the invoking user, published, with the workbook indexed.
    private static async Task<Guid> PublishIndexedPackAsync(RuntimeFixture runtime)
    {
        var access = OntologyTestServices.Access(runtime.Db, runtime.UserId, Permissions.Ontology.Create);
        var packs = new OntologyPackCommandService(new OntologyPackRepository(runtime.Db), access, new OntologyServiceTests.FunctionCatalog(),
            new NoAudit(), NullLogger<OntologyPackCommandService>.Instance, new OntologyTestServices.NoSourceIndexer());
        var imported = (await packs.ImportAsync(runtime.Agent.TenantId, runtime.UserId, new(OntologyLanguageTests.ExampleFile()), default)).Value!;
        Assert.True((await packs.PublishAsync(runtime.Agent.TenantId, runtime.UserId, imported.PackId, imported.VersionId, default)).IsSuccess);
        var sources = new Lumora.Core.Application.Features.Ontology.Engine.OntologySourceService(new OntologyPackRepository(runtime.Db),
            new OntologySourceFileRepository(runtime.Db), new OntologyObjectRepository(runtime.Db), access,
            new OntologyEngineTests.MemoryBlobStorage(), new OntologyActionRepository(runtime.Db), TestFiles.Service(runtime.Db),
            OntologyTestServices.Callers(runtime.Db, access),
            NullLogger<Lumora.Core.Application.Features.Ontology.Engine.OntologySourceService>.Instance);
        Assert.True((await sources.UploadAsync(runtime.Agent.TenantId, runtime.UserId, imported.PackId, EstimatesWorkbook.FileName,
            EstimatesWorkbook.Create(), default)).IsSuccess);
        OntologyTestServices.Use(runtime.Agent, imported.PackId);
        await runtime.Db.SaveChangesAsync();
        return imported.PackId;
    }

    private sealed class NoAudit : Lumora.Core.Application.Features.Audit.Interfaces.IAuditLogWriter
    {
        public Task WriteAsync(Lumora.Core.Application.Features.Audit.Contracts.AuditLogEntry entry, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    [Fact]
    public async Task Files_cited_by_any_model_call_of_a_reply_are_delivered_once()
    {
        AiGeneratedFile First = new("cntr_1", "cfile_a", "a.csv"), Second = new("cntr_1", "cfile_b", "b.md");
        static IReadOnlyList<AiChatStreamEvent> Citing(IReadOnlyList<AiChatStreamEvent> turn, params AiGeneratedFile[] files) =>
            [.. turn.SkipLast(1), turn[^1] with { GeneratedFiles = files }];
        using var runtime = new RuntimeFixture(withKnowledge: true,
            Citing(ScriptedChatRuntime.ToolCallTurn(Conversation, [Search("call_1", "shot blasting")], 12, 3), First),
            Citing(ScriptedChatRuntime.TextTurn(Conversation, "Saved a.csv and b.md.", 30, 9), First, Second));
        runtime.GeneratedFiles.Files[("cntr_1", "cfile_a")] = "x,y\n1,2\n"u8.ToArray();
        runtime.GeneratedFiles.Files[("cntr_1", "cfile_b")] = "# Notes\n"u8.ToArray();

        var events = await runtime.StreamAsync();

        Assert.Equal(["cfile_a", "cfile_b"], runtime.GeneratedFiles.Downloads);
        Assert.Equal(["a.csv", "b.md"], events[^1].Attachments!.Select(item => item.FileName));
    }

    [Fact]
    public async Task A_knowledge_search_call_is_traced_answered_and_cited()
    {
        using var runtime = new RuntimeFixture(withKnowledge: true,
            ScriptedChatRuntime.ToolCallTurn(Conversation, [Search("call_1", "shot blasting")], 12, 3),
            ScriptedChatRuntime.TextTurn(Conversation, "100 kg/m2 met the target [S1].", 30, 9));

        var events = await runtime.StreamAsync();

        Assert.Equal([AgentChatStreamEventType.Started, AgentChatStreamEventType.ToolCallStarted,
            AgentChatStreamEventType.ToolCallCompleted, AgentChatStreamEventType.Delta, AgentChatStreamEventType.Completed],
            events.Select(item => item.Type));
        Assert.Equal("knowledge.search", events[1].FunctionName);
        Assert.Equal("shot blasting", events[1].InputSummary);
        Assert.Equal(events[1].StepId, events[2].StepId);
        Assert.Equal(AgentRunStepStatus.Succeeded, events[2].StepStatus);
        var citation = Assert.Single(events[^1].Citations!);
        Assert.Equal("S1", citation.Marker);
        Assert.Equal(runtime.KnowledgeFileId, citation.KnowledgeFileId);
        Assert.Equal("report_2024.pdf", citation.FileName);

        Assert.Equal(2, runtime.Provider.Requests.Count);
        var first = runtime.Provider.Requests[0];
        Assert.Null(first.VectorStoreIds);
        Assert.Equal("knowledge_search", Assert.Single(first.Tools!).Name);
        Assert.StartsWith(runtime.Instructions, first.Instructions);
        var continuation = runtime.Provider.Requests[1];
        Assert.Equal("", continuation.Message);
        Assert.Equal(Conversation, continuation.ProviderConversationId);
        var result = Assert.Single(continuation.ToolResults!);
        Assert.Equal("call_1", result.CallId);
        Assert.Contains("[S1] report_2024.pdf", result.Content);
        Assert.Equal("shot blasting", Assert.Single(runtime.Search.Queries));

        var run = await runtime.StoredRunAsync();
        Assert.Equal(AgentRunStatus.Completed, run.Status);
        Assert.Equal("TEST_POLICY_V1", run.PolicyVersion);
        Assert.Equal(2, run.ModelCallCount);
        Assert.Equal(42, run.InputTokenCount);
        Assert.Equal(12, run.OutputTokenCount);
        var step = Assert.Single(run.Steps);
        Assert.Equal(AgentRunStepKind.ToolCall, step.Kind);
        Assert.Equal(AgentRunStepStatus.Succeeded, step.Status);
        Assert.Equal("call_1", step.ProviderCallId);
        Assert.Contains("shot blasting", step.Input);
        Assert.Contains("\"marker\":\"S1\"", step.Output);
        Assert.NotNull(step.CompletedAt);
        Assert.Equal("S1", JsonDocument.Parse(run.Citations!.RootElement.GetRawText()).RootElement[0]
            .GetProperty("marker").GetString());
        var usage = await runtime.Db.AiUsageRecord.SingleAsync();
        Assert.Equal(42, usage.InputTokenCount);
        Assert.Equal(12, usage.OutputTokenCount);
    }

    [Fact]
    public async Task Parallel_calls_run_in_order_and_return_in_one_continuation()
    {
        using var runtime = new RuntimeFixture(withKnowledge: true,
            ScriptedChatRuntime.ToolCallTurn(Conversation, [Search("call_a", "bridge"), Search("call_b", "airport")]),
            ScriptedChatRuntime.TextTurn(Conversation, "Both reports [S1]."));

        var events = await runtime.StreamAsync();

        Assert.Equal(2, events.Count(item => item.Type == AgentChatStreamEventType.ToolCallStarted));
        Assert.Equal(["call_a", "call_b"], runtime.Provider.Requests[1].ToolResults!.Select(result => result.CallId));
        Assert.Equal(["bridge", "airport"], runtime.Search.Queries);
        var run = await runtime.StoredRunAsync();
        Assert.Equal([1, 2], run.Steps.OrderBy(step => step.Sequence).Select(step => step.Sequence));
        Assert.All(run.Steps, step => Assert.Equal(AgentRunStepStatus.Succeeded, step.Status));
    }

    [Fact]
    public async Task Invalid_and_unknown_calls_fail_visibly_and_the_model_can_recover()
    {
        using var runtime = new RuntimeFixture(withKnowledge: true,
            ScriptedChatRuntime.ToolCallTurn(Conversation,
                [new("call_bad", "knowledge_search", "{}"), new("call_unknown", "drop_tables", "{}")]),
            ScriptedChatRuntime.TextTurn(Conversation, "I could not search."));

        var events = await runtime.StreamAsync();

        var completed = events.Where(item => item.Type == AgentChatStreamEventType.ToolCallCompleted).ToArray();
        Assert.All(completed, item => Assert.Equal(AgentRunStepStatus.Failed, item.StepStatus));
        Assert.Equal([OntologyFunctionErrorCodes.InvalidArguments, OntologyFunctionErrorCodes.UnknownFunction],
            completed.Select(item => item.ErrorCode));
        var results = runtime.Provider.Requests[1].ToolResults!;
        Assert.Contains("'query' is required", results[0].Content);
        Assert.Contains("not available", results[1].Content);
        Assert.Empty(runtime.Search.Queries);
        Assert.Equal(AgentRunStatus.Completed, (await runtime.StoredRunAsync()).Status);
    }

    [Fact]
    public async Task Hitting_the_model_call_limit_stops_the_run_explicitly()
    {
        using var runtime = new RuntimeFixture(withKnowledge: true, new AgentRuntimeOptions { MaxModelCalls = 2 },
            ScriptedChatRuntime.ToolCallTurn(Conversation, [Search("call_1", "a")]),
            ScriptedChatRuntime.ToolCallTurn(Conversation, [Search("call_2", "b")]));

        Assert.Equal(AgentRunErrorCodes.ModelCallLimit, (await Assert.ThrowsAsync<AgentReplyFailedException>(() => runtime.StreamAsync())).ErrorCode);

        var run = await runtime.StoredRunAsync();
        Assert.Equal(AgentRunStatus.LimitReached, run.Status);
        Assert.Equal(AgentRunErrorCodes.ModelCallLimit, run.ErrorCode);
        Assert.Equal(2, run.ModelCallCount);
        Assert.Null(run.AssistantMessageId);
        Assert.Equal(2, runtime.Provider.Requests.Count);
        Assert.Single(await runtime.Db.AgentChatMessage.ToArrayAsync());
        // The last allowed call offers no function and asks for the answer (2026-11-27).
        Assert.NotNull(runtime.Provider.Requests[0].Tools);
        Assert.Null(runtime.Provider.Requests[1].Tools);
        Assert.EndsWith(AgentRunLoop.FinalStepInstruction, runtime.Provider.Requests[1].Instructions);
    }

    // 2026-11-27: a reply that reaches its last model call answers with what the tools returned, instead of stopping
    // between a tool call and its result.
    [Fact]
    public async Task The_last_allowed_model_call_answers_instead_of_calling_more_tools()
    {
        using var runtime = new RuntimeFixture(withKnowledge: true, new AgentRuntimeOptions { MaxModelCalls = 2 },
            ScriptedChatRuntime.ToolCallTurn(Conversation, [Search("call_1", "a")]),
            ScriptedChatRuntime.TextTurn(Conversation, "Here is what I found."));

        await runtime.StreamAsync();

        var run = await runtime.StoredRunAsync();
        Assert.Equal((AgentRunStatus.Completed, 2), (run.Status, run.ModelCallCount));
        Assert.Equal("call_1", Assert.Single(runtime.Provider.Requests[1].ToolResults!).CallId);
        Assert.Null(runtime.Provider.Requests[1].Tools);
    }

    [Fact]
    public async Task A_slow_function_times_out_and_the_reply_still_completes()
    {
        using var runtime = new RuntimeFixture(withKnowledge: true, new AgentRuntimeOptions { FunctionTimeoutSeconds = 1 },
            ScriptedChatRuntime.ToolCallTurn(Conversation, [Search("call_1", "slow")]),
            ScriptedChatRuntime.TextTurn(Conversation, "Search timed out."));
        runtime.Search.Hang = true;

        var events = await runtime.StreamAsync();

        var completed = Assert.Single(events, item => item.Type == AgentChatStreamEventType.ToolCallCompleted);
        Assert.Equal(OntologyFunctionErrorCodes.FunctionTimeout, completed.ErrorCode);
        Assert.Equal(AgentRunStatus.Completed, (await runtime.StoredRunAsync()).Status);
    }

    [Fact]
    public async Task Stopping_during_a_function_call_cancels_the_run_and_its_step()
    {
        using var runtime = new RuntimeFixture(withKnowledge: true,
            ScriptedChatRuntime.ToolCallTurn(Conversation, [Search("call_1", "slow")]),
            ScriptedChatRuntime.TextTurn(Conversation, "never"));
        runtime.Search.Hang = true;
        using var stop = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runtime.StreamAsync(stop, cancelOn: AgentChatStreamEventType.ToolCallStarted));

        var run = await runtime.StoredRunAsync();
        Assert.Equal(AgentRunStatus.Cancelled, run.Status);
        Assert.Null(run.ErrorCode);
        Assert.Equal(AgentRunStepStatus.Cancelled, Assert.Single(run.Steps).Status);
        Assert.Single(runtime.Provider.Requests);
    }

    [Fact]
    public async Task A_provider_failure_after_a_tool_step_fails_the_run_but_keeps_the_trace()
    {
        using var runtime = new RuntimeFixture(withKnowledge: true,
            ScriptedChatRuntime.ToolCallTurn(Conversation, [Search("call_1", "a")]),
            [new(ProviderConversationId: Conversation, IsStarted: true), new(Error: "ProviderUnavailable")]);

        Assert.Equal(AgentRunErrorCodes.ProviderUnavailable, (await Assert.ThrowsAsync<AgentReplyFailedException>(() => runtime.StreamAsync())).ErrorCode);

        var run = await runtime.StoredRunAsync();
        Assert.Equal(AgentRunStatus.Failed, run.Status);
        Assert.Equal(AgentRunErrorCodes.ProviderUnavailable, run.ErrorCode);
        Assert.Equal(AgentRunStepStatus.Succeeded, Assert.Single(run.Steps).Status);
        Assert.Null(run.AssistantMessageId);
    }

    [Fact]
    public async Task Missing_usage_on_any_model_call_leaves_totals_unknown()
    {
        using var runtime = new RuntimeFixture(withKnowledge: true,
            ScriptedChatRuntime.ToolCallTurn(Conversation, [Search("call_1", "a")], null, null),
            ScriptedChatRuntime.TextTurn(Conversation, "Done [S1].", 30, 9));

        await runtime.StreamAsync();

        var run = await runtime.StoredRunAsync();
        Assert.Null(run.InputTokenCount);
        Assert.Null(run.OutputTokenCount);
        var usage = await runtime.Db.AiUsageRecord.SingleAsync();
        Assert.Null(usage.InputTokenCount);
        Assert.Equal(AiUsageCostStatus.UsageUnavailable, usage.CostStatus);
    }

    [Fact]
    public async Task Reasoning_summaries_are_requested_streamed_and_stored_as_one_step()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false, reasoningModel: true,
            new AiChatStreamEvent[]
            {
                new(ProviderConversationId: Conversation, IsStarted: true),
                new(ProviderConversationId: Conversation, ReasoningText: "Checking "),
                new(ProviderConversationId: Conversation, ReasoningText: "the times."),
                new(Text: "3 h 25 min.", ProviderConversationId: Conversation),
                new(ProviderConversationId: Conversation, IsCompleted: true, InputTokenCount: 5, OutputTokenCount: 9)
            });

        var events = await runtime.StreamAsync();

        Assert.True(Assert.Single(runtime.Provider.Requests).IncludeReasoningSummary);
        var reasoning = events.Where(item => item.Type == AgentChatStreamEventType.Reasoning).ToArray();
        Assert.Equal(["Checking ", "the times."], reasoning.Select(item => item.Text));
        Assert.Single(reasoning.Select(item => item.StepId).Distinct());
        Assert.NotNull(events[^1].ThinkingMs);
        var step = Assert.Single((await runtime.StoredRunAsync()).Steps);
        Assert.Equal(AgentRunStepKind.Reasoning, step.Kind);
        Assert.Equal("Checking the times.", step.Output);
        Assert.Equal(AgentRunStepStatus.Succeeded, step.Status);

        // Restored history carries the reasoning text so it is still shown after reload.
        var page = await runtime.Query.ListMessagesAsync(runtime.Agent.TenantId, runtime.UserId, runtime.Agent.Id,
            events[0].SessionId!.Value, null, 20, default);
        Assert.Equal("Checking the times.", Assert.Single(page.Value!.Items[1].Run!.Steps).Text);
    }

    [Fact]
    public async Task Models_without_the_reasoning_flag_never_request_summaries()
    {
        using var runtime = new RuntimeFixture(withKnowledge: false, ScriptedChatRuntime.TextTurn(Conversation, "Hi."));
        await runtime.StreamAsync();
        Assert.False(Assert.Single(runtime.Provider.Requests).IncludeReasoningSummary);
    }

    [Fact]
    public async Task The_json_route_returns_activity_and_citations_on_the_assistant_message()
    {
        using var runtime = new RuntimeFixture(withKnowledge: true,
            ScriptedChatRuntime.ToolCallTurn(Conversation, [Search("call_1", "shot blasting")]),
            ScriptedChatRuntime.TextTurn(Conversation, "Answer [S1]."));

        var result = await runtime.Command.SendMessageAsync(runtime.Send(), default);

        Assert.True(result.IsSuccess);
        var assistant = result.Value!.Messages[^1];
        Assert.Equal(AgentChatMessageRole.Assistant, assistant.Role);
        Assert.Equal("knowledge.search", Assert.Single(assistant.Run!.Steps).Name);
        Assert.Equal("S1", Assert.Single(assistant.Citations!).Marker);
        Assert.Null(result.Value.Messages[0].Run);
        Assert.Equal(AgentRunStatus.Completed, (await runtime.StoredRunAsync()).Status);
    }

    [Fact]
    public async Task History_restores_activity_and_citations_after_reload()
    {
        using var runtime = new RuntimeFixture(withKnowledge: true,
            ScriptedChatRuntime.ToolCallTurn(Conversation, [Search("call_1", "shot blasting")]),
            ScriptedChatRuntime.TextTurn(Conversation, "Answer [S1]."));
        var events = await runtime.StreamAsync();
        runtime.Db.ChangeTracker.Clear();

        var page = await runtime.Query.ListMessagesAsync(runtime.Agent.TenantId, runtime.UserId, runtime.Agent.Id,
            events[0].SessionId!.Value, null, 20, default);

        Assert.True(page.IsSuccess);
        var (user, assistant) = (page.Value!.Items[0], page.Value.Items[1]);
        Assert.Null(user.Run);
        Assert.Equal(events[0].RunId, assistant.Run!.Id);
        var step = Assert.Single(assistant.Run.Steps);
        Assert.Equal("knowledge.search", step.Name);
        Assert.Equal("shot blasting", step.InputSummary);
        Assert.NotNull(step.DurationMs);
        Assert.Equal("report_2024.pdf", Assert.Single(assistant.Citations!).FileName);

        var detail = await runtime.Query.GetRunAsync(runtime.Agent.TenantId, runtime.UserId, runtime.Agent.Id,
            events[0].SessionId!.Value, assistant.Run.Id, default);
        Assert.Contains("shot blasting", Assert.Single(detail.Value!.Steps).Input);
        var other = await runtime.Query.GetRunAsync(runtime.Agent.TenantId, Guid.NewGuid(), runtime.Agent.Id,
            events[0].SessionId!.Value, assistant.Run.Id, default);
        Assert.Equal(AgentChatErrors.RunNotFound, other.Error);
    }

    [Fact]
    public async Task The_json_route_persists_nothing_when_the_run_fails()
    {
        using var runtime = new RuntimeFixture(withKnowledge: true,
            ScriptedChatRuntime.ToolCallTurn(Conversation, [Search("call_1", "a")]),
            [new(ProviderConversationId: Conversation, IsStarted: true), new(Error: "ProviderUnavailable")]);

        var result = await runtime.Command.SendMessageAsync(runtime.Send(), default);

        Assert.Equal(AgentChatErrors.ProviderUnavailable, result.Error);
        Assert.Empty(await runtime.Db.AgentChatSession.IgnoreQueryFilters().ToArrayAsync());
        Assert.Empty(await runtime.Db.AgentRun.IgnoreQueryFilters().ToArrayAsync());
    }

    private sealed class RuntimeFixture : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create(ignoreTransactions: true);
        public Guid UserId { get; } = Guid.NewGuid();
        public AgentEntity Agent { get; }
        public Guid KnowledgeFileId { get; private set; }
        public string Instructions => Agent.Instructions!;
        public ScriptedChatRuntime Provider { get; }
        public RecordingSearch Search { get; } = new();
        public AgentChatCommandService Command { get; }
        public AgentChatQueryService Query { get; }
        public AgentChatCommandServiceFactory.GeneratedFiles GeneratedFiles { get; } = new();

        public RuntimeFixture(bool withKnowledge, params IReadOnlyList<AiChatStreamEvent>[] turns)
            : this(withKnowledge, null, false, turns) { }

        public RuntimeFixture(bool withKnowledge, AgentRuntimeOptions options, params IReadOnlyList<AiChatStreamEvent>[] turns)
            : this(withKnowledge, options, false, turns) { }

        public RuntimeFixture(bool withKnowledge, bool reasoningModel, params IReadOnlyList<AiChatStreamEvent>[] turns)
            : this(withKnowledge, null, reasoningModel, turns) { }

        private RuntimeFixture(bool withKnowledge, AgentRuntimeOptions? options, bool reasoningModel,
            IReadOnlyList<AiChatStreamEvent>[] turns)
        {
            Provider = new ScriptedChatRuntime(turns);
            var model = new AiModelDeploymentEntity
            {
                Type = AiModelType.Chat,
                DeploymentName = "model",
                DisplayName = "Model",
                Metadata = reasoningModel ? JsonDocument.Parse("""{"supportsReasoningSummary":true}""") : null
            };
            Agent = new AgentEntity
            {
                TenantId = Guid.NewGuid(),
                Name = "Knowledge agent",
                Status = AgentStatus.Ready,
                Instructions = "Policy-Version: TEST_POLICY_V1\n\n## Role\nAnswer from the reports."
            };
            Agent.DeploymentModels.Add(new AgentDeploymentModelEntity
            {
                AgentId = Agent.Id,
                TenantId = Agent.TenantId,
                AiModelDeploymentId = model.Id,
                AiModelDeployment = model,
                IsDefault = true
            });
            Agent.OntologyFunctions.AddRange(OntologyFunctionApiNames.Defaults.Select(name => new AgentOntologyFunctionEntity
            {
                TenantId = Agent.TenantId,
                AgentId = Agent.Id,
                FunctionApiName = name
            }));
            Db.Add(Agent);
            if (withKnowledge)
            {
                Db.Add(new AgentProviderBindingEntity
                {
                    AgentId = Agent.Id,
                    TenantId = Agent.TenantId,
                    Provider = AgentProviderNames.MicrosoftFoundry,
                    ProviderVectorStoreId = "vs-agent",
                    ModelDeploymentName = "model",
                    RuntimeType = AgentRuntimeType.Prompt,
                    InteractionMode = AgentInteractionMode.Text,
                    IsActive = true,
                    Status = AgentProviderBindingStatus.Ready
                });
                var file = new AgentKnowledgeFileEntity
                {
                    TenantId = Agent.TenantId,
                    AgentId = Agent.Id,
                    ProviderFileId = "file-1",
                    FileName = "report_2024.pdf",
                    File = TestFiles.Stored(Db, Agent.TenantId, "report", purpose: FilePurpose.Knowledge),
                    ContentType = "application/pdf",
                    Status = KnowledgeFileStatus.Indexed
                };
                Db.Add(file);
                KnowledgeFileId = file.Id;
                Search.Hits = [new("file-1", "report_2024.pdf", "Shot blasting at 100 kg/m2 met the adhesion target.", 0.9)];
            }
            Db.SaveChanges();

            var sessions = new AgentChatSessionRepository(Db);
            var attachments = new AgentChatAttachmentService(new AgentRepository(Db), sessions,
                new AgentChatAttachmentRepository(Db), new NoStorage(), new RecordingProviderCleanup(), TestFiles.Service(Db),
                TestFiles.Repository(Db), new UnitOfWork(Db), NullLogger<AgentChatAttachmentService>.Instance);
            Command = AgentChatCommandServiceFactory.Create(Db, new MicrosoftFoundryAgentChatProviderService(Provider),
                attachments, new NoPricing(), new NoTitles(), Search, options, generatedFiles: GeneratedFiles);
            Query = new(System.Reflection.DispatchProxy.Create<IAgentQueryService, UnusedQuery>(), new AgentRepository(Db),
                sessions, new AgentRunRepository(Db), OntologyTestServices.Actions(Db));
        }

        public SendAgentChatMessageCommand Send() => new(Agent.Id, Agent.TenantId, UserId, null, "What does the report say?");

        public async Task<List<AgentChatStreamEvent>> StreamAsync(
            CancellationTokenSource? cancellation = null, AgentChatStreamEventType? cancelOn = null)
        {
            var token = cancellation?.Token ?? default;
            var result = await Command.StreamMessageAsync(Send(), token);
            Assert.True(result.IsSuccess);
            var events = new List<AgentChatStreamEvent>();
            await foreach (var item in result.Value!.WithCancellation(token))
            {
                events.Add(item);
                if (item.Type == cancelOn) cancellation!.Cancel();
            }
            return events;
        }

        public async Task<AgentRunEntity> StoredRunAsync()
        {
            Db.ChangeTracker.Clear();
            return await Db.AgentRun.IgnoreQueryFilters().Include(run => run.Steps).SingleAsync();
        }

        public void Dispose() => Db.Dispose();
    }

    private sealed class RecordingSearch : IKnowledgeSearchService
    {
        public IReadOnlyList<KnowledgeSearchHit> Hits { get; set; } = [];
        public bool Hang { get; set; }
        public List<string> Queries { get; } = [];

        public async Task<Result<IReadOnlyList<KnowledgeSearchHit>>> SearchAsync(
            string vectorStoreId, string query, int maxResults, CancellationToken cancellationToken)
        {
            Queries.Add(query);
            if (Hang) await Task.Delay(Timeout.Infinite, cancellationToken);
            return Result<IReadOnlyList<KnowledgeSearchHit>>.Success(Hits);
        }
    }

    public class UnusedQuery : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) =>
            throw new NotSupportedException(method?.Name);
    }

    private sealed class NoPricing : IAiUsagePricing
    {
        public AiUsagePrice? GetPrice(Lumora.Core.Domain.Entities.AiModelDeploymentEntity deployment) => null;
    }

    private sealed class NoTitles : IAgentChatTitleService
    {
        public Task<SuggestedConversationTitle?> SuggestAsync(string modelDeploymentName, string message,
            CancellationToken cancellationToken) => Task.FromResult<SuggestedConversationTitle?>(null);
    }

    private sealed class NoStorage : IChatAttachmentStorage
    {
        public string CreateUploadUrl(string blobName, DateTimeOffset expiresAt) => throw new NotSupportedException();
        public Task<ChatBlobProperties?> InspectAsync(string blobName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<byte[]> ReadAsync(string blobName, string etag, long maxBytes, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task DeleteAsync(string blobName, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
