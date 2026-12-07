using Lumora.Core.Application.Features.Agents.Plugins;
using Lumora.Core.Application.Features.Agents.Sessions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class PersonalPluginTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    [Fact]
    public async Task A_person_adds_supported_plugins_and_has_at_most_the_workspace_limit_on()
    {
        await using var db = InMemoryAppDb.Create();
        var (a, b, c, disabled) = await SeedAsync(db, limit: 2);
        var service = AgentChatCommandServiceFactory.PersonalPlugins(db);

        Assert.True((await service.AddAsync(TenantId, UserId, a, default)).Value);
        Assert.True((await service.AddAsync(TenantId, UserId, b, default)).Value);
        // Over the limit a plugin is added turned off, and cannot be turned on until another is off.
        Assert.False((await service.AddAsync(TenantId, UserId, c, default)).Value);
        Assert.Contains("at most 2", (await service.SetOnAsync(TenantId, UserId, c, true, default)).Error!.Message);
        Assert.True((await service.SetOnAsync(TenantId, UserId, a, false, default)).IsSuccess);
        Assert.True((await service.SetOnAsync(TenantId, UserId, c, true, default)).IsSuccess);
        Assert.False((await service.AddAsync(TenantId, UserId, disabled, default)).IsSuccess);

        var list = await service.ListAsync(TenantId, UserId, [new("Helper", [a])], default);
        Assert.Equal((2, 2, 3), (list.Limit, list.OnCount, list.Items.Count));
        var first = list.Items.Single(item => item.ConnectorId == a);
        Assert.Equal((true, false), (first.Added, first.On));
        Assert.Equal(["Helper"], first.UsedByAgents);
        // Someone else's choices are their own.
        Assert.Equal(0, (await service.ListAsync(TenantId, Guid.NewGuid(), [], default)).OnCount);
    }

    [Fact]
    public async Task A_built_in_plugin_is_offered_for_adding_only_where_an_agent_taking_own_plugins_lacks_it()
    {
        await using var db = InMemoryAppDb.Create();
        var (a, b, _, _) = await SeedAsync(db, limit: 5);
        var service = AgentChatCommandServiceFactory.PersonalPlugins(db);
        async Task<(bool A, bool B, string[] Accepting)> Offered(params AgentPluginUse[] uses)
        {
            var list = await service.ListAsync(TenantId, UserId, uses, default);
            return (list.Items.Single(item => item.ConnectorId == a).Addable, list.Items.Single(item => item.ConnectorId == b).Addable,
                [.. list.AcceptingAgents]);
        }

        var closed = await Offered(new AgentPluginUse("Closed", [a]));
        Assert.Equal((false, true), (closed.A, closed.B));
        Assert.Empty(closed.Accepting);
        // The only agent taking own plugins already has it.
        Assert.False((await Offered(new AgentPluginUse("Open", [a], AcceptsPersonal: true))).A);
        var other = await Offered(new AgentPluginUse("Closed", [a]), new AgentPluginUse("Other", [], AcceptsPersonal: true));
        Assert.True(other.A);
        Assert.Equal(["Other"], other.Accepting);
    }

    [Fact]
    public async Task A_turn_uses_the_agents_plugins_less_the_off_ones_and_personal_ones_only_where_accepted()
    {
        await using var db = InMemoryAppDb.Create();
        var (a, b, c, _) = await SeedAsync(db, limit: 5);
        var service = AgentChatCommandServiceFactory.PersonalPlugins(db);
        await service.AddAsync(TenantId, UserId, b, default);
        await service.AddAsync(TenantId, UserId, c, default);
        // Turned off without adding: the agent that brings it no longer uses it for this person.
        await service.SetOnAsync(TenantId, UserId, a, false, default);

        var closed = new AgentSessionSetup(Connectors: [a, b]);
        Assert.Equal([b], await service.ForTurnAsync(TenantId, UserId, closed, null, default));
        // A call waiting for a decision keeps its plugin even when turned off meanwhile.
        Assert.Equal([a, b], await service.ForTurnAsync(TenantId, UserId, closed, ["a"], default));
        Assert.Equal([b, c], await service.ForTurnAsync(TenantId, UserId, closed with { PersonalPlugins = true }, null, default));
        Assert.Empty(await service.ForTurnAsync(TenantId, UserId, new AgentSessionSetup(), null, default));
        Assert.Equal([b, c], await service.ForTurnAsync(TenantId, UserId, new AgentSessionSetup(PersonalPlugins: true), null, default));

        // A lowered limit keeps the longest-on one; 0 turns personal plugins off.
        await SetLimitAsync(db, 1);
        Assert.Equal([b], await service.ForTurnAsync(TenantId, UserId, new AgentSessionSetup(PersonalPlugins: true), null, default));
        await SetLimitAsync(db, 0);
        Assert.Empty(await service.ForTurnAsync(TenantId, UserId, new AgentSessionSetup(PersonalPlugins: true), null, default));
        Assert.Contains("turned personal plugins off", (await service.AddAsync(TenantId, UserId, a, default)).Error!.Message);
    }

    [Fact]
    public async Task Turning_a_built_in_plugin_on_again_forgets_the_choice_and_removing_deletes_the_sign_in()
    {
        await using var db = InMemoryAppDb.Create();
        var (a, b, _, _) = await SeedAsync(db, limit: 5);
        var service = AgentChatCommandServiceFactory.PersonalPlugins(db);

        await service.SetOnAsync(TenantId, UserId, a, false, default);
        Assert.Equal(1, await db.Set<AgentPersonPluginEntity>().CountAsync());
        await service.SetOnAsync(TenantId, UserId, a, true, default);
        Assert.Equal(0, await db.Set<AgentPersonPluginEntity>().CountAsync());

        await service.AddAsync(TenantId, UserId, b, default);
        db.Add(new AgentConnectorUserTokenEntity { TenantId = TenantId, UserId = UserId, ConnectorId = b, ProtectedAccessToken = "p:token" });
        await db.SaveChangesAsync();
        Assert.True((await service.RemoveAsync(TenantId, UserId, b, default)).IsSuccess);
        Assert.Equal(0, await db.Set<AgentPersonPluginEntity>().CountAsync());
        Assert.Equal(0, await db.Set<AgentConnectorUserTokenEntity>().CountAsync());
    }

    [Fact]
    public async Task A_turn_sends_no_more_servers_than_it_has_places_the_agents_own_first()
    {
        await using var db = InMemoryAppDb.Create();
        var builtIn = Enumerable.Range(0, 5).Select(index => Connector($"agent{index}")).ToArray();
        var own = Enumerable.Range(0, 7).Select(index => Connector($"own{index}")).ToArray();
        var skillsOnly = Connector("skills", url: "");
        var notSignedIn = Connector("signin", mode: AgentConnectorAuthMode.Personal);
        db.AddRange([.. builtIn, .. own, skillsOnly, notSignedIn]);
        db.Add(new TenantAgentPolicyEntity { TenantId = TenantId, PersonalPluginLimit = AgentConnectorLimits.MaxPersonalOn });
        await db.SaveChangesAsync();
        var service = AgentChatCommandServiceFactory.PersonalPlugins(db);
        foreach (var connector in new[] { skillsOnly, notSignedIn }.Concat(own))
            await service.AddAsync(TenantId, UserId, connector.Id, default);

        var chosen = await service.ForTurnAsync(TenantId, UserId,
            new AgentSessionSetup(Connectors: builtIn.Select(item => item.Id).ToArray(), PersonalPlugins: true), null, default);

        // Five places are left: the skills and the plugin still waiting for a sign-in take none of them.
        Assert.Equal([.. builtIn.Select(item => item.Id), skillsOnly.Id, notSignedIn.Id, .. own.Take(5).Select(item => item.Id)], chosen);
    }

    private static AgentConnectorEntity Connector(string label, string? url = null,
        AgentConnectorAuthMode mode = AgentConnectorAuthMode.Shared) => new()
        {
            TenantId = TenantId,
            Name = label,
            Label = label,
            ServerUrl = url ?? $"https://mcp.example.com/{label}",
            AuthMode = mode
        };

    [Fact]
    public void An_agent_that_only_accepts_personal_plugins_keeps_that_setting()
    {
        var stored = AgentSessionSetupJson.Write(new AgentSessionSetup(PersonalPlugins: true));
        Assert.True(AgentSessionSetupJson.Read(stored)!.PersonalPlugins);
    }

    private static async Task<(Guid A, Guid B, Guid C, Guid Disabled)> SeedAsync(CoreTestDbContext db, int limit)
    {
        var ids = new Guid[4];
        var labels = new[] { "a", "b", "c", "off" };
        for (var index = 0; index < labels.Length; index++)
        {
            var connector = new AgentConnectorEntity
            {
                TenantId = TenantId,
                Name = labels[index],
                Label = labels[index],
                ServerUrl = $"https://mcp.example.com/{labels[index]}",
                IsEnabled = index < 3
            };
            ids[index] = connector.Id;
            db.Add(connector);
        }
        db.Add(new TenantAgentPolicyEntity { TenantId = TenantId, PersonalPluginLimit = limit });
        await db.SaveChangesAsync();
        return (ids[0], ids[1], ids[2], ids[3]);
    }

    private static async Task SetLimitAsync(CoreTestDbContext db, int limit)
    {
        var policy = await db.Set<TenantAgentPolicyEntity>().AsTracking().SingleAsync(item => item.TenantId == TenantId);
        policy.PersonalPluginLimit = limit;
        await db.SaveChangesAsync();
    }
}
