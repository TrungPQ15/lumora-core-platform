using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lumora.Core.Tests;

// Phase 19: approval of connector calls.
public sealed class Phase19Tests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    private static SaveAgentConnectorRequest Connector(string label, AgentConnectorApprovalMode mode, bool readOnlyOnly = false) =>
        new(label, label, $"https://{label}.example.com/mcp", "", null, readOnlyOnly, null, ApprovalMode: mode);

    [Fact]
    public async Task Runs_without_a_person_never_wait_and_chats_keep_the_mode_and_the_persons_choices()
    {
        using var db = InMemoryAppDb.Create();
        var service = AgentChatCommandServiceFactory.Connectors(db);
        var assisted = (await service.CreateAsync(TenantId, Connector("assisted", AgentConnectorApprovalMode.Assisted), default)).Value!;
        var ask = (await service.CreateAsync(TenantId, Connector("ask", AgentConnectorApprovalMode.Ask), default)).Value!;
        var all = (await service.CreateAsync(TenantId, Connector("all", AgentConnectorApprovalMode.AllowAll), default)).Value!;
        var person = Guid.NewGuid();
        await service.RememberAsync(TenantId, person, ask.Id, "create_issue", default);
        await service.RememberAsync(TenantId, person, ask.Id, "create_issue", default);
        await db.SaveChangesAsync();
        Assert.Equal(1, await db.Set<AgentConnectorToolGrantEntity>().CountAsync());

        var unattended = await service.ResolveAsync(TenantId, [assisted.Id, ask.Id, all.Id], default);
        Assert.Equal(["assisted", "all"], unattended.Select(item => item.Label));
        Assert.All(unattended, item => Assert.Equal(AgentConnectorApprovalMode.AllowAll, item.Approval));
        Assert.True(unattended[0].ReadOnlyOnly);
        Assert.False(unattended[1].ReadOnlyOnly);

        var chat = await service.ResolveAsync(TenantId, [assisted.Id, ask.Id, all.Id], default, person);
        Assert.Equal([AgentConnectorApprovalMode.Assisted, AgentConnectorApprovalMode.Ask, AgentConnectorApprovalMode.AllowAll],
            chat.Select(item => item.Approval));
        Assert.False(chat[0].ReadOnlyOnly);
        Assert.Equal(["create_issue"], chat[1].AlwaysAllowedTools);
        Assert.Empty((await service.ResolveAsync(TenantId, [ask.Id], default, Guid.NewGuid()))[0].AlwaysAllowedTools!);
    }

    [Fact]
    public void The_run_approves_remembered_and_allow_all_calls_asks_in_chat_and_denies_without_a_person()
    {
        AgentChatMcpServer Server(string label, AgentConnectorApprovalMode mode, params string[] remembered) =>
            new(label, label, $"https://{label}.example.com/mcp", "", null, false, [], mode, remembered);
        var servers = new[] { Server("ask", AgentConnectorApprovalMode.Ask, "known"), Server("all", AgentConnectorApprovalMode.AllowAll) };
        var requests = new AgentToolApprovalRequest[]
        {
            new("1", "ask", "known", null), new("2", "ask", "new_tool", null), new("3", "all", "anything", null), new("4", "gone", "x", null)
        };
        var chat = new OntologyFunctionContext(TenantId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new(),
            Signals: new OntologySessionSignals(), Connectors: servers);

        var (decided, ask) = AgentRunLoop.SplitApprovals(requests, chat);
        Assert.Equal([new AgentToolApprovalDecision("1", true), new("3", true), new("4", false)], decided);
        Assert.Equal("2", Assert.Single(ask).Id);

        var (unattended, none) = AgentRunLoop.SplitApprovals(requests, chat with { Signals = null });
        Assert.Empty(none);
        Assert.Equal([true, false, true, false], unattended.Select(item => item.Approved));
    }

    [Fact]
    public async Task People_see_and_remove_only_their_own_always_allowed_tools()
    {
        using var db = InMemoryAppDb.Create();
        var service = AgentChatCommandServiceFactory.Connectors(db);
        var tracker = (await service.CreateAsync(TenantId, Connector("tracker", AgentConnectorApprovalMode.Ask), default)).Value!;
        var me = Guid.NewGuid();
        var someone = Guid.NewGuid();
        await service.RememberAsync(TenantId, me, tracker.Id, "create_issue", default);
        await service.RememberAsync(TenantId, someone, tracker.Id, "create_issue", default);
        await db.SaveChangesAsync();

        var mine = Assert.Single(await service.ListGrantsAsync(TenantId, me, default));
        Assert.Equal(("tracker", "create_issue"), (mine.ConnectorName, mine.ToolName));
        var theirs = Assert.Single(await service.ListGrantsAsync(TenantId, someone, default));
        Assert.False((await service.RemoveGrantAsync(TenantId, me, theirs.Id, default)).IsSuccess);
        Assert.True((await service.RemoveGrantAsync(TenantId, me, mine.Id, default)).IsSuccess);
        Assert.Empty(await service.ListGrantsAsync(TenantId, me, default));
        Assert.Single(await service.ListGrantsAsync(TenantId, someone, default));
        // Removing the connector removes its grants (cascade in the database).
    }

    [Fact]
    public async Task The_approval_mode_is_saved_and_must_be_known()
    {
        using var db = InMemoryAppDb.Create();
        var service = AgentChatCommandServiceFactory.Connectors(db);
        var saved = await service.CreateAsync(TenantId, Connector("docs", AgentConnectorApprovalMode.Ask), default);
        Assert.Equal(AgentConnectorApprovalMode.Ask, saved.Value!.ApprovalMode);
        Assert.False((await service.CreateAsync(TenantId, Connector("bad", (AgentConnectorApprovalMode)9), default)).IsSuccess);
    }
}
