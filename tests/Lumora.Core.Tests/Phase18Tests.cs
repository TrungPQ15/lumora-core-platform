using System.Text.Json;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Agents.Sessions;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lumora.Core.Tests;

// Phase 18: MCP connectors, memory.
public sealed class Phase18Tests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    private static CoreTestDbContext Db() => InMemoryAppDb.Create();

    private static SaveAgentConnectorRequest Docs(string label = "docs", string url = "https://learn.example.com/api/mcp") =>
        new("Product docs", label, url, "Searches the product documentation", null, ReadOnlyOnly: true, AllowedTools: null);

    [Fact]
    public async Task A_connector_keeps_its_token_protected_and_never_returns_it()
    {
        using var db = Db();
        var service = AgentChatCommandServiceFactory.Connectors(db);

        var created = await service.CreateAsync(TenantId, Docs() with { Token = " secret " }, default);

        Assert.True(created.IsSuccess);
        Assert.True(created.Value!.HasToken);
        Assert.Equal("p:secret", (await db.Set<AgentConnectorEntity>().SingleAsync()).ProtectedToken);
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(created.Value));

        // Null keeps the token, "" removes it.
        var kept = await service.UpdateAsync(TenantId, created.Value.Id, Docs() with { Name = "Docs" }, default);
        Assert.True(kept.Value!.HasToken);
        var removed = await service.UpdateAsync(TenantId, created.Value.Id, Docs() with { Token = "" }, default);
        Assert.False(removed.Value!.HasToken);
    }

    [Theory]
    [InlineData("Docs", "https://example.com/mcp")]
    [InlineData("docs-1", "https://example.com/mcp")]
    [InlineData("docs", "http://example.com/mcp")]
    [InlineData("docs", "https://localhost:5000/mcp")]
    [InlineData("docs", "https://127.0.0.1/mcp")]
    [InlineData("docs", "https://192.168.1.10/mcp")]
    [InlineData("docs", "https://10.0.0.5/mcp")]
    [InlineData("docs", "https://user:pass@example.com/mcp")]
    public async Task Labels_must_be_simple_and_servers_public_https(string label, string url)
    {
        using var db = Db();
        var result = await AgentChatCommandServiceFactory.Connectors(db).CreateAsync(TenantId, Docs(label, url), default);
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task A_connector_offers_read_only_tools_or_listed_tools_and_labels_are_unique()
    {
        using var db = Db();
        var service = AgentChatCommandServiceFactory.Connectors(db);
        Assert.True((await service.CreateAsync(TenantId, Docs(), default)).IsSuccess);
        Assert.False((await service.CreateAsync(TenantId, Docs(), default)).IsSuccess);
        // Another workspace may use the same label.
        Assert.True((await service.CreateAsync(Guid.NewGuid(), Docs(), default)).IsSuccess);

        // Phase 19: a connector may offer all its tools; calls that change data can wait for the person.
        Assert.True((await service.CreateAsync(TenantId, Docs("all_tools") with { ReadOnlyOnly = false }, default)).IsSuccess);
        var listed = await service.CreateAsync(TenantId,
            Docs("tracker") with { ReadOnlyOnly = false, AllowedTools = [" create_issue ", "create_issue", ""] }, default);
        Assert.Equal(["create_issue"], listed.Value!.AllowedTools);
        Assert.False((await service.CreateAsync(TenantId, Docs("other") with { AllowedTools = ["bad name"] }, default)).IsSuccess);
    }

    [Fact]
    public async Task Runs_get_enabled_connectors_in_the_agents_order_with_readable_tokens_only()
    {
        using var db = Db();
        var service = AgentChatCommandServiceFactory.Connectors(db);
        var docs = (await service.CreateAsync(TenantId, Docs() with { Token = "t1" }, default)).Value!;
        var tracker = (await service.CreateAsync(TenantId,
            Docs("tracker") with { ReadOnlyOnly = false, AllowedTools = ["create_issue"] }, default)).Value!;
        var off = (await service.CreateAsync(TenantId, Docs("off") with { IsEnabled = false }, default)).Value!;
        var broken = (await service.CreateAsync(TenantId, Docs("broken") with { Token = "t2" }, default)).Value!;
        (await db.Set<AgentConnectorEntity>().SingleAsync(item => item.Id == broken.Id)).ProtectedToken = "lost-key";
        await db.SaveChangesAsync();

        // As in direct chat (a person can decide); runs without a person are covered in Phase19Tests.
        var resolved = await service.ResolveAsync(TenantId, [tracker.Id, off.Id, broken.Id, Guid.NewGuid(), docs.Id], default, Guid.NewGuid());

        Assert.Equal(["tracker", "docs"], resolved.Select(item => item.Label));
        Assert.Equal((null, false), (resolved[0].Token, resolved[0].ReadOnlyOnly));
        Assert.Equal(["create_issue"], resolved[0].AllowedTools);
        Assert.Equal("t1", resolved[1].Token);
        // Another workspace's runs never get them.
        Assert.Empty(await service.ResolveAsync(Guid.NewGuid(), [docs.Id], default));
    }

    [Fact]
    public void Setup_rules_limit_connectors_per_agent()
    {
        Assert.Null(AgentSessionSetupRules.Check(new AgentSessionSetup(Connectors: [Guid.NewGuid()])));
        Assert.NotNull(AgentSessionSetupRules.Check(new AgentSessionSetup(Connectors: Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray())));
        var id = Guid.NewGuid();
        Assert.NotNull(AgentSessionSetupRules.Check(new AgentSessionSetup(Connectors: [id, id])));
        // A setup with only connectors is kept.
        Assert.NotNull(AgentSessionSetupJson.Write(new AgentSessionSetup(Connectors: [id])));
        Assert.Equal([id], AgentVersions.Read(AgentVersions.Write(new AgentVersionSnapshot(null, [], null, null, null,
            new AgentSessionSetup(Connectors: [id]))))!.SessionSetup!.ConnectorList);
    }

    [Fact]
    public void Instructions_list_connectors_and_memories_without_grounding_rules()
    {
        var tools = new[]
        {
            new OntologyFunctionTool("connectors_call", OntologyFunctionApiNames.ConnectorsCall, "Connectors", "", "{}", OntologyFunctionKind.ProviderHosted),
            new OntologyFunctionTool("memory_update", OntologyFunctionApiNames.MemoryUpdate, "Memory", "", "{}")
        };
        var text = AgentRunInstructions.Compose("Be helpful.", tools,
            connectors: [new("docs", "Product docs", "https://learn.example.com/api/mcp", "Searches the documentation", "t", true, [])],
            memories: [("M1", "Prefers answers in Vietnamese")])!;

        Assert.Contains("## Connectors", text);
        Assert.Contains("- docs (Product docs): Searches the documentation", text);
        Assert.Contains("## Memory", text);
        Assert.Contains("- [M1] Prefers answers in Vietnamese", text);
        Assert.Contains("memory_update", text);
        Assert.DoesNotContain("LumoraOntology functions", text);
        Assert.DoesNotContain("\"t\"", text);
        Assert.Contains("You do not remember anything", AgentRunInstructions.Compose(null, tools, memories: [])!);
    }

    [Fact]
    public async Task Memory_saves_forgets_and_stays_within_its_limits()
    {
        using var db = Db();
        var repository = new AgentMemoryRepository(db);
        var userId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        db.Add(new AgentMemoryEntity { TenantId = TenantId, UserId = userId, AgentId = agentId, Content = "Name is Lan" });
        // Someone else's memory of the same agent is never touched.
        db.Add(new AgentMemoryEntity { TenantId = TenantId, UserId = Guid.NewGuid(), AgentId = agentId, Content = "Other person" });
        await db.SaveChangesAsync();
        var scope = new AgentMemoryScope(await repository.ListAsync(TenantId, userId, agentId, default));
        var context = new OntologyFunctionContext(TenantId, userId, agentId, Guid.NewGuid(), Guid.NewGuid(), new(), Memory: scope);
        var function = new MemoryUpdateFunction(repository);
        JsonElement Args(object value) => JsonSerializer.SerializeToElement(value);

        Assert.True(await function.IsAvailableAsync(context, default));
        Assert.False(await function.IsAvailableAsync(context with { Memory = null }, default));

        var saved = await function.ExecuteAsync(context,
            Args(new { remember = new[] { "Prefers short answers", "prefers SHORT answers", "Name is Lan" }, forget = new[] { "M1" } }), default);
        Assert.True(saved.Succeeded);
        await db.SaveChangesAsync();
        var mine = await repository.ListAsync(TenantId, userId, agentId, default);
        Assert.Equal(["Prefers short answers", "Name is Lan"], mine.Select(item => item.Content).Order().Reverse());
        Assert.Equal(["M2", "M3"], scope.Entries.Select(entry => entry.Label));
        Assert.Equal(2, await db.Set<AgentMemoryEntity>().CountAsync(item => item.UserId == userId));
        Assert.Equal(3, await db.Set<AgentMemoryEntity>().CountAsync());

        Assert.False((await function.ExecuteAsync(context, Args(new { forget = new[] { "M9" } }), default)).Succeeded);
        Assert.False((await function.ExecuteAsync(context, Args(new { }), default)).Succeeded);
        Assert.False((await function.ExecuteAsync(context, Args(new { remember = new[] { new string('x', 301) } }), default)).Succeeded);

        for (var index = 0; index < 28; index++) scope.Add($"fact {index}");
        var full = await function.ExecuteAsync(context, Args(new { remember = new[] { "one more" } }), default);
        Assert.False(full.Succeeded);
        Assert.Contains("Memory is full", full.ModelContent);
        Assert.Equal("+ a · − M2", function.SummarizeInput(Args(new { remember = new[] { "a" }, forget = new[] { "M2" } })));
    }

    [Fact]
    public async Task People_list_and_delete_only_their_own_memories()
    {
        using var db = Db();
        var userId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        var other = new AgentMemoryEntity { TenantId = TenantId, UserId = Guid.NewGuid(), AgentId = agentId, Content = "Other" };
        var mine = new AgentMemoryEntity { TenantId = TenantId, UserId = userId, AgentId = agentId, Content = "Mine", CreatedAt = DateTime.UtcNow.AddMinutes(-2) };
        db.AddRange(other, mine,
            new AgentMemoryEntity { TenantId = TenantId, UserId = userId, AgentId = agentId, Content = "Mine 2", CreatedAt = DateTime.UtcNow.AddMinutes(-1) },
            new AgentMemoryEntity { TenantId = TenantId, UserId = userId, AgentId = Guid.NewGuid(), Content = "Other agent" });
        await db.SaveChangesAsync();
        var service = new AgentMemoryService(new AgentMemoryRepository(db));

        Assert.Equal(["Mine", "Mine 2"], (await service.ListMineAsync(TenantId, userId, agentId, default)).Select(item => item.Content));
        Assert.Equal(0, await service.DeleteMineAsync(TenantId, userId, agentId, other.Id, default));
        Assert.Equal(1, await service.DeleteMineAsync(TenantId, userId, agentId, mine.Id, default));
        Assert.Equal(1, await service.DeleteMineAsync(TenantId, userId, agentId, null, default));
        Assert.Equal(["Other", "Other agent"], await db.Set<AgentMemoryEntity>().Select(item => item.Content).OrderBy(item => item).ToArrayAsync());
    }

    [Fact]
    public void Memory_is_opt_in_and_groups_offer_web_search_but_not_memory()
    {
        Assert.Contains(OntologyFunctionApiNames.MemoryUpdate, OntologyFunctionApiNames.All);
        Assert.DoesNotContain(OntologyFunctionApiNames.MemoryUpdate, OntologyFunctionApiNames.Defaults);
        Assert.DoesNotContain(OntologyFunctionApiNames.ConnectorsCall, OntologyFunctionApiNames.All);
        Assert.Contains(OntologyFunctionApiNames.WebSearch, AgentGroupRunProcessor.GroupFunctions);
        Assert.DoesNotContain(OntologyFunctionApiNames.MemoryUpdate, AgentGroupRunProcessor.GroupFunctions);
    }
}
