using Lumora.Core.Application.Common;
using Lumora.Identity.Platform.Abstractions.Contracts;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.DataLifecycle;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Features.DataLifecycle;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>Deletion and retention (2026-11-26): the trash is one list across kinds, newest first, searchable and paged.</summary>
public sealed class DataLifecycleTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly DateTime Start = new(2026, 11, 26, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task The_trash_merges_kinds_newest_first_and_pages_and_searches_in_order()
    {
        var bikes = Enumerable.Range(1, 25).Select(i => Row($"Bike {i:00}", Start.AddMinutes(-2 * i))).ToList();
        var stations = Enumerable.Range(1, 5).Select(i => Row($"Station {i}", Start.AddMinutes(-2 * i + 1))).ToList();
        using var setup = Setup([Permissions.Agent.Delete, Permissions.Ontology.Manage], ("agents", bikes), ("ontology-packs", stations));

        var first = (await setup.Service.ListTrashAsync(TenantId, new TrashQuery(PageSize: 10), default)).Value!;
        Assert.Equal(30, first.Total);
        Assert.Equal(["Station 1", "Bike 01", "Station 2", "Bike 02"], first.Items.Take(4).Select(item => item.Name));
        var third = (await setup.Service.ListTrashAsync(TenantId, new TrashQuery(Page: 3, PageSize: 10), default)).Value!;
        Assert.Equal(["Bike 16", "Bike 25"], new[] { third.Items[0].Name, third.Items[^1].Name });
        var all = new List<string>();
        for (var page = 1; page <= 3; page++)
            all.AddRange((await setup.Service.ListTrashAsync(TenantId, new TrashQuery(Page: page, PageSize: 10), default)).Value!.Items.Select(item => item.Name));
        Assert.Equal(30, all.Distinct().Count());

        var found = (await setup.Service.ListTrashAsync(TenantId, new TrashQuery(Search: "  STATION "), default)).Value!;
        Assert.Equal((5, "Station 1"), (found.Total, found.Items[0].Name));
        var oneKind = (await setup.Service.ListTrashAsync(TenantId, new TrashQuery(Kind: "agents", Search: "bike 1"), default)).Value!;
        Assert.Equal(10, oneKind.Total);
        Assert.All(oneKind.Items, item => Assert.Equal("agents", item.Kind));
        Assert.Equal(30, oneKind.Items[0].DeletesAt!.Value.Subtract(oneKind.Items[0].DeletedAt).TotalDays);

        Assert.Equal(DataLifecycleErrors.InvalidPage, (await setup.Service.ListTrashAsync(TenantId, new TrashQuery(PageSize: 500), default)).Error);
        Assert.Equal(DataLifecycleErrors.UnknownKind, (await setup.Service.ListTrashAsync(TenantId, new TrashQuery(Kind: "helmets"), default)).Error);
    }

    [Fact]
    public async Task A_kind_the_caller_cannot_delete_is_left_out_of_the_trash()
    {
        using var setup = Setup([Permissions.Agent.Delete], ("agents", [Row("Bike desk", Start)]), ("ontology-packs", [Row("Stations", Start)]));
        var page = (await setup.Service.ListTrashAsync(TenantId, new TrashQuery(), default)).Value!;
        Assert.Equal((1, "Bike desk"), (page.Total, page.Items.Single().Name));
    }

    // 2026-11-27: CAN_UPDATE_SETTINGS is every member's own settings; the tenant's retention needs CAN_MANAGE_RETENTION.
    [Fact]
    public async Task A_member_sees_and_changes_none_of_the_tenants_retention()
    {
        using var member = Setup([Permissions.Settings.View, Permissions.Settings.Update, Permissions.Agent.Chat],
            ("agents", [Row("Bike desk", Start)]));
        Assert.Empty((await member.Service.GetRetentionAsync(TenantId, default)).Value!.Kinds);
        Assert.Equal(DataLifecycleErrors.Forbidden,
            (await member.Service.UpdateRetentionAsync(TenantId, Guid.NewGuid(), "agents", new UpdateRetentionRequest(1), default)).Error);
        Assert.Equal(0, (await member.Service.ListTrashAsync(TenantId, new TrashQuery(), default)).Value!.Total);

        using var admin = Setup([Permissions.Settings.ManageRetention], ("agents", [Row("Bike desk", Start)]));
        var kinds = (await admin.Service.GetRetentionAsync(TenantId, default)).Value!.Kinds;
        Assert.Equal(["agents", "ontology-packs"], kinds.Select(kind => kind.Kind));
        Assert.All(kinds, kind => Assert.True(kind.CanManage));
        Assert.Equal(0, kinds[0].TrashCount);
    }

    private static (string Name, DateTime DeletedAt) Row(string name, DateTime deletedAt) => (name, deletedAt);

    // The real agent and ontology pack handlers over the in-memory database (only their trash query is used here).
    private static Fixture Setup(string[] permissions, params (string Kind, List<(string Name, DateTime DeletedAt)> Rows)[] kinds)
    {
        var db = InMemoryAppDb.Create();
        foreach (var (kind, rows) in kinds)
            foreach (var (name, deletedAt) in rows)
                db.Add(kind == "agents"
                    ? new AgentEntity { TenantId = TenantId, Name = name, ArchivedAt = deletedAt }
                    : new OntologyPackEntity { TenantId = TenantId, ApiName = $"Pack{Guid.NewGuid():N}", DisplayName = name, CreatedByUserId = Guid.NewGuid(), ArchivedAt = deletedAt });
        db.SaveChanges();
        var services = new ServiceCollection();
        services.AddSingleton<CoreDbContext>(db);
        services.AddScoped(provider => new AgentDeletableHandler(provider.GetRequiredService<CoreDbContext>(), null!, null!, null!, null!, null!,
            NullLogger<AgentDeletableHandler>.Instance));
        services.AddScoped(provider => new OntologyPackDeletableHandler(provider.GetRequiredService<CoreDbContext>(), null!));
        services.AddSingleton(new DeletableRegistration(new DeletableKind("agents", "Agents", DeletableScope.Tenant, Permissions.Agent.Delete),
            typeof(AgentDeletableHandler)));
        services.AddSingleton(new DeletableRegistration(new DeletableKind("ontology-packs", "Ontology packs", DeletableScope.Tenant, Permissions.Ontology.Manage),
            typeof(OntologyPackDeletableHandler)));
        var provider = services.BuildServiceProvider();
        var catalog = new DeletableCatalog(provider.GetServices<DeletableRegistration>());
        return new Fixture(db, new DataLifecycleService(db, catalog, provider.GetRequiredService<IServiceScopeFactory>(), new User(permissions),
            new NoAudit(), NullLogger<DataLifecycleService>.Instance));
    }

    private sealed record Fixture(CoreTestDbContext Db, DataLifecycleService Service) : IDisposable
    {
        public void Dispose() => Db.Dispose();
    }

    private sealed class User(string[] permissions) : ICurrentUser
    {
        public CurrentUserDescriptor Current => new(true, Guid.Empty.ToString(), TenantId.ToString(), null, []);
        public Guid? UserId => Guid.NewGuid();
        public Guid? TenantId => DataLifecycleTests.TenantId;
        public bool IsAuthenticated => true;
        public string? Email => null;
        public IReadOnlyCollection<string> Permissions => permissions;
    }

    private sealed class NoAudit : IAuditLogWriter
    {
        public Task WriteAsync(AuditLogEntry entry, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
