using Lumora.Core.Application.Features.Agents.Sessions;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Features.Ontology.Services;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

// Phase 23: ontologies read databases directly, packs import packs, Lumora ships its own packs, agents read several packs.
public sealed class Phase23Tests
{
    [Theory]
    [InlineData("SELECT a.id, a.name FROM rental.area a", null)]
    [InlineData("WITH recent AS (SELECT 1 AS x) SELECT x FROM recent", null)]
    [InlineData("SELECT 'DELETE; --' AS text_value FROM t", null)]
    [InlineData("DELETE FROM rental.area", "starts with SELECT")]
    [InlineData("SELECT 1; DROP TABLE rental.area", "one statement")]
    [InlineData("SELECT 1 -- hidden", "Comments")]
    [InlineData("SELECT pg_sleep(10)", "pg_sleep")]
    [InlineData("SELECT set_config('statement_timeout', '0', true)", "SET_CONFIG")]
    [InlineData("SELECT * INTO copy FROM rental.area", "INTO")]
    [InlineData("WITH gone AS (DELETE FROM t RETURNING *) SELECT * FROM gone", "DELETE")]
    [InlineData("SELECT * FROM t FOR UPDATE", "UPDATE")]
    [InlineData("SELECT $1", "Dollar")]
    public void Mapping_queries_must_be_one_read_only_statement(string query, string? problem)
    {
        var result = OntologySqlQueryCheck.Check(query);
        if (problem is null) Assert.Null(result);
        else Assert.Contains(problem, result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Reads_are_composed_with_parameters_the_tenant_and_a_limit()
    {
        var (type, binding) = Trips();
        var kinds = OntologyValues.KindsOf(type, Model([type], [binding]));
        var tenant = Guid.NewGuid();
        var injection = "x'; DROP TABLE rental.trip; --";
        var query = new OntologyObjectQuery(tenant, Guid.NewGuid(), "Trip",
            [new("rider", OntologyFilterOperator.Equals, OntologyValueKind.Text, [injection]),
             new("minutes", OntologyFilterOperator.GreaterThan, OntologyValueKind.Number, ["10"])], null, 21);

        var command = OntologySqlComposer.Compose(type, binding, kinds, query, tenant, null).Value!;

        Assert.DoesNotContain("DROP", command.Sql, StringComparison.Ordinal);
        Assert.Contains(injection, command.Parameters.Select(item => item.Value));
        Assert.Contains("(s0.\"tenant_id\")::text = @p0", command.Sql, StringComparison.Ordinal);
        Assert.Equal(tenant.ToString(), command.Parameters[0].Value);
        Assert.Contains("LEFT JOIN (SELECT trip_id, amount FROM rental.payment) AS s1 ON s0.\"trip_id\" = s1.\"trip_id\"", command.Sql, StringComparison.Ordinal);
        Assert.Contains("::numeric > @p2::numeric", command.Sql, StringComparison.Ordinal);
        Assert.EndsWith("ORDER BY o.\"k\" LIMIT 21", command.Sql, StringComparison.Ordinal);
        Assert.Equal(["trip_id", "rider", "minutes", "fare"], command.Properties);

        var summary = OntologySqlComposer.Compose(type, binding, kinds, query with { Filters = [] }, null,
            (OntologyAggregateFunction.Sum, "minutes", "rider")).Value!;
        Assert.True(summary.IsAggregate);
        Assert.Contains("sum((o.\"p2\")::numeric)", summary.Sql, StringComparison.Ordinal);
        Assert.Contains("GROUP BY 1 ORDER BY 2 DESC, 1 LIMIT 50", summary.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("tenant_id\")::text =", summary.Sql, StringComparison.Ordinal);

        // A mapping query that writes is refused before anything runs.
        var writing = binding with { SqlSources = [new("trips", "DELETE FROM rental.trip", ["trip_id"])] };
        Assert.False(OntologySqlComposer.Compose(type, writing, kinds, query, tenant, null).IsSuccess);
    }

    [Fact]
    public void Lumora_core_ships_as_a_tenant_filtered_pack_and_a_product_pack_imports_it()
    {
        var catalog = new OntologySystemPackCatalog([CoreRegistration(), ProductRegistration()]);
        var core = catalog.Packs.Single(pack => pack.ApiName == "lumora_core");
        Assert.Null(core.Error);
        Assert.Equal(["Department", "DepartmentMembership", "Invitation", "Member", "Role", "RoleAssignment"], core.Model!.ObjectTypes.Select(type => type.ApiName).Order());
        Assert.All(core.Model.Datasources, binding =>
        {
            Assert.Equal((OntologyBackingSourceKind.Sql, "app"), (binding.Kind, binding.Source));
            // Every row is filtered by tenant, except reference rows every organization shares (the roles).
            Assert.True(binding.TenantField == "TenantId" || (binding.ObjectType == "Role" && binding.Global == true), binding.ObjectType);
            Assert.All(binding.SqlSources!, source => Assert.Null(OntologySqlQueryCheck.Check(source.Query)));
        });
        Assert.DoesNotContain(OntologyModelValidator.Validate(core.Model, new HashSet<string>()), issue => issue.Severity == OntologyIssueSeverity.Error);

        var product = catalog.Packs.Single(pack => pack.ApiName == "sample_product");
        Assert.Null(product.Error);
        Assert.Equal(["lumora_core"], product.Model!.ImportList);
        var link = Assert.Single(product.Model.LinkTypes);
        Assert.Equal(("Member", "Visit", "UserId"), (link.Source.ObjectType, link.Target.ObjectType, link.ForeignKeyProperty));
        Assert.True(Assert.Single(product.Model.Datasources).Global is null);
    }

    // P23-D7: a migration that renames a column Core's mapping reads fails here, not in an agent's answer.
    [Fact]
    public void Core_mappings_read_only_tables_and_columns_of_the_ef_model()
    {
        var catalog = new OntologySystemPackCatalog(CoreRegistrations());
        var options = new DbContextOptionsBuilder<CoreTestDbContext>().UseNpgsql("Host=localhost;Database=model_only").Options;
        using var db = new CoreTestDbContext(options);
        Assert.Equal(["lumora_ai", "lumora_billing", "lumora_core", "lumora_operations", "lumora_support"], catalog.Packs.Select(pack => pack.ApiName).Order());
        foreach (var pack in catalog.Packs)
        {
            Assert.True(pack.Error is null, $"{pack.ApiName}: {pack.Error}");
            // Validated with what it imports, as publishing does.
            var core = catalog.Packs.Single(item => item.ApiName == "lumora_core").Model!;
            var composed = pack.Model!.ImportList.Contains("lumora_core")
                ? pack.Model with
                {
                    ObjectTypes = [.. pack.Model.ObjectTypes, .. core.ObjectTypes],
                    LinkTypes = [.. pack.Model.LinkTypes, .. core.LinkTypes],
                    Datasources = [.. pack.Model.Datasources, .. core.Datasources]
                }
                : pack.Model;
            Assert.DoesNotContain(OntologyModelValidator.Validate(composed, new HashSet<string>()), issue => issue.Severity == OntologyIssueSeverity.Error);
            AssertMappingsMatch(pack.Model!, db.Model);
            // No mapping reads a secret: hashes, tokens, codes or message contents.
            Assert.DoesNotContain(pack.Model!.Datasources.SelectMany(binding => binding.SqlSources!), source =>
                Regex.IsMatch(source.Query, "PasswordHash|TokenHash|ProtectedToken|AccessToken|RefreshToken|TwoFactor|\"Content\"|SubmittedText|Instructions|AnswerJson", RegexOptions.IgnoreCase));
        }
        var all = catalog.Packs.SelectMany(pack => pack.Model!.ObjectTypes.Select(type => type.ApiName)).ToArray();
        Assert.Equal(all.Length, all.Distinct().Count());
        Assert.Equal(["lumora_core"], catalog.Packs.Single(pack => pack.ApiName == "lumora_billing").Model!.ImportList);
        // A premium member: an active subscription; the subscription links to the member it belongs to.
        var billing = catalog.Packs.Single(pack => pack.ApiName == "lumora_billing").Model!;
        Assert.Contains(billing.LinkTypes, link => link.Source.ObjectType == "Member" && link.Target.ObjectType == "Subscription");
        // Notifications belong to one person: a Viewer sees their own, Editors and Owners all of them.
        var notification = catalog.Packs.Single(pack => pack.ApiName == "lumora_operations").Model!.ObjectTypes.Single(type => type.ApiName == "Notification");
        var row = Assert.Single(notification.Security!.Rows!);
        Assert.Equal(("UserId", OntologyCallerValues.UserId), (row.Property, row.Value!.Value.GetString()));
        Assert.Equal([OntologyRole.Editor, OntologyRole.Owner], notification.Security.AllRowsRoles);
    }

    [Fact]
    public async Task System_packs_are_added_once_per_tenant_and_follow_new_defaults_while_untouched()
    {
        using var fixture = new OntologyServiceTests.Fixture();
        var catalog = new OntologySystemPackCatalog([CoreRegistration()]);
        await Sync(fixture, catalog);
        await Sync(fixture, catalog);

        var pack = LumoraPack(fixture);
        Assert.Equal("lumora_core", pack.SystemKey);
        var version = Assert.Single(pack.Versions);
        Assert.Equal((OntologyPackVersionStatus.Published, catalog.Packs[0].ContentHash), (version.Status, version.ContentHash));
        Assert.Equal(OntologyPackParts.Hash(catalog.Packs[0].Model!), pack.SystemBaseHash);
        var listed = (await fixture.Queries(fixture.Admin, Permissions.Ontology.Manage).ListAsync(fixture.TenantId, fixture.Admin, default)).Value!;
        Assert.Equal("lumora_core", Assert.Single(listed).SystemKey);

        // Phase 24: a new default is published for a pack nobody changed; a rename made meanwhile is kept.
        Assert.True((await fixture.Commands(fixture.Admin, Permissions.Ontology.Manage).UpdateAsync(fixture.TenantId, fixture.Admin, pack.Id,
            new("Our people", "Renamed by us"), default)).IsSuccess);
        await Sync(fixture, new OntologySystemPackCatalog([CoreRegistration(DepartmentRelabelled)]));
        pack = LumoraPack(fixture);
        Assert.Equal(2, pack.Versions.Count(item => item.Status == OntologyPackVersionStatus.Published));
        Assert.Equal(("Our people", "Renamed by us"), (pack.DisplayName, pack.Description));
    }

    // Phase 24 (P24-D1 to D4): a Lumora pack is edited like any pack; a new default waits and merges with the pack's changes.
    [Fact]
    public async Task A_customized_lumora_pack_keeps_its_changes_when_the_default_changes()
    {
        using var fixture = new OntologyServiceTests.Fixture();
        await Sync(fixture, new OntologySystemPackCatalog([CoreRegistration()]));
        var pack = LumoraPack(fixture);
        var admin = fixture.Commands(fixture.Admin, Permissions.Ontology.Manage);
        var defaults = new OntologyLumoraDefaultService(new OntologyPackRepository(fixture.Db),
            OntologyTestServices.Access(fixture.Db, fixture.Admin, Permissions.Ontology.Manage), new OntologySystemPackCatalog([CoreRegistration(DepartmentRelabelled)]));

        // Customize: Member gets our own description; publish it.
        var draft = (await admin.CreateDraftAsync(fixture.TenantId, fixture.Admin, pack.Id, default)).Value!;
        var member = draft.Definitions.ObjectTypes.Single(type => type.ApiName == "Member");
        Assert.True((await admin.UpsertDefinitionAsync(fixture.TenantId, fixture.Admin, pack.Id, draft.Id, OntologyDefinitionKind.ObjectType, "Member",
            JsonSerializer.SerializeToElement(member with { Description = "Everyone in our school." }, OntologyJson.Options), default)).IsSuccess);
        Assert.True((await admin.PublishAsync(fixture.TenantId, fixture.Admin, pack.Id, draft.Id, default)).IsSuccess);

        // Lumora ships a new default (Department relabelled): the customized pack is not overwritten, the update waits.
        await Sync(fixture, new OntologySystemPackCatalog([CoreRegistration(DepartmentRelabelled)]));
        pack = LumoraPack(fixture);
        Assert.Equal(2, pack.Versions.Count);
        var status = (await defaults.StatusAsync(fixture.TenantId, fixture.Admin, pack.Id, default)).Value!;
        Assert.False(status.FollowsDefault);
        Assert.Equal(["ObjectType:Member"], status.Customized.Select(item => item.Key));
        Assert.True(status.UpdateAvailable);
        Assert.Equal(["ObjectType:Department"], status.UpdateChanges.Select(item => item.Key));

        // Applying it: a draft with both our Member and Lumora's new Department, no conflict.
        var applied = (await defaults.ApplyUpdateAsync(fixture.TenantId, fixture.Admin, pack.Id, default)).Value!;
        Assert.Empty(applied.Conflicts);
        var merged = (await fixture.Queries(fixture.Admin, Permissions.Ontology.Manage).GetVersionAsync(fixture.TenantId, fixture.Admin, pack.Id, applied.VersionId, default)).Value!;
        Assert.Equal("Everyone in our school.", merged.Definitions.ObjectTypes.Single(type => type.ApiName == "Member").Description);
        Assert.Contains(merged.Definitions.ObjectTypes.Single(type => type.ApiName == "Department").Properties, property => property.DisplayName == "Department title");
        Assert.False((await defaults.StatusAsync(fixture.TenantId, fixture.Admin, pack.Id, default)).Value!.UpdateAvailable);

        // Restore one item, then the whole pack.
        await defaults.RestoreAsync(fixture.TenantId, fixture.Admin, pack.Id, new("ObjectType:Member"), default);
        status = (await defaults.StatusAsync(fixture.TenantId, fixture.Admin, pack.Id, default)).Value!;
        Assert.True(status.FollowsDefault, string.Join(", ", status.Customized.Select(item => item.Key)));
        Assert.True(status.HasDraft);
        Assert.True((await defaults.RestoreAsync(fixture.TenantId, fixture.Admin, pack.Id, new(), default)).IsSuccess);

        // Nothing is locked: the binding's SQL can be edited too (the admin is responsible).
        var binding = merged.Definitions.Datasources.Single(item => item.ObjectType == "Department");
        var edited = binding with { SqlSources = [binding.SqlSources![0] with { Query = binding.SqlSources[0].Query + " WHERE d.\"ParentId\" IS NULL" }] };
        Assert.True((await admin.UpsertDefinitionAsync(fixture.TenantId, fixture.Admin, pack.Id, applied.VersionId, OntologyDefinitionKind.Datasource,
            "Department", JsonSerializer.SerializeToElement(edited, OntologyJson.Options), default)).IsSuccess);
        Assert.Equal(OntologyErrors.AccessDenied, (await fixture.Commands(fixture.Viewer).CreateDraftAsync(fixture.TenantId, fixture.Viewer, pack.Id, default)).Error);
    }

    [Fact]
    public void The_merge_keeps_both_sides_and_reports_conflicts()
    {
        var header = new OntologyPackHeader("p", "p");
        OntologyModel Of(params ObjectTypeDefinition[] types) => new(header, null, [], types, [], [], [], []);
        var a = Person();
        var aChangedByLumora = a with { Description = "Lumora words." };
        var aChangedByUs = a with { Description = "Our words." };
        var b = a with { ApiName = "Pet", DisplayName = "Pet" };
        var c = a with { ApiName = "Car", DisplayName = "Car" };

        // Lumora changed A and removed B; we added C: all three apply.
        var (parts, conflicts) = OntologyPackParts.Merge(Of(a, b), Of(aChangedByLumora), Of(a, b, c));
        Assert.Equal(["ObjectType:Car", "ObjectType:Person"], parts.Keys.Order());
        Assert.Contains("Lumora words.", parts["ObjectType:Person"].Text);
        Assert.Empty(conflicts);

        // Both changed A: ours is kept and reported; Lumora removed B that we changed: ours is kept and reported.
        (parts, conflicts) = OntologyPackParts.Merge(Of(a, b), Of(aChangedByLumora), Of(aChangedByUs, b with { Description = "Ours." }));
        Assert.Contains("Our words.", parts["ObjectType:Person"].Text);
        Assert.Contains("ObjectType:Pet", parts.Keys);
        Assert.Equal(["ObjectType:Person", "ObjectType:Pet"], conflicts.Select(item => item.Key));

        // We removed A, Lumora left it alone: it stays removed.
        (parts, _) = OntologyPackParts.Merge(Of(a, b), Of(a, b), Of(b));
        Assert.Equal(["ObjectType:Pet"], parts.Keys);
    }

    private static Task Sync(OntologyServiceTests.Fixture fixture, OntologySystemPackCatalog catalog) =>
        new OntologySystemPackSync(catalog, new OntologyPackRepository(fixture.Db), NullLogger<OntologySystemPackSync>.Instance).EnsureAsync(fixture.TenantId, default);

    private static OntologyPackEntity LumoraPack(OntologyServiceTests.Fixture fixture)
    {
        fixture.Db.ChangeTracker.Clear();
        return Assert.Single(fixture.Db.Set<OntologyPackEntity>().Include(item => item.Versions).Where(item => item.TenantId == fixture.TenantId));
    }

    private static string DepartmentRelabelled(string model) => model.Replace("\"Department name\"@en", "\"Department title\"@en", StringComparison.Ordinal);

    [Fact]
    public async Task Imports_bring_types_with_their_pack_and_conflicts_are_errors()
    {
        using var fixture = new OntologyServiceTests.Fixture();
        var basePack = await PublishAsync(fixture, Model([Person()], [PersonBinding()], "people_base"));
        var visits = Visits();
        var withImport = await PublishAsync(fixture, Model([visits.Type], [visits.Binding], "clinic", imports: ["people_base"],
            links: [VisitLink()]));

        var composer = new OntologyModelComposer(new OntologyPackRepository(fixture.Db));
        var version = await new OntologyPackRepository(fixture.Db).GetLatestPublishedAsync(fixture.TenantId, withImport, default);
        var composed = await composer.ComposeAsync(fixture.TenantId, withImport, OntologyModelCodec.FromVersion(version!.Pack, version), default);
        Assert.Empty(composed.Issues);
        Assert.Equal(basePack, composed.TypePacks["Person"]);
        Assert.Contains(composed.Model.ObjectTypes, type => type.ApiName == "Person");
        Assert.Equal(["people_base"], version.Imports);

        // Defining the imported name again is an error that blocks publishing.
        var conflicting = Model([Person(), visits.Type], [PersonBinding(), visits.Binding], "clinic_two", imports: ["people_base"]);
        var imported = (await fixture.Commands(fixture.Owner).ImportAsync(fixture.TenantId, fixture.Owner, new(File(conflicting)), default)).Value!;
        var validation = (await fixture.Queries(fixture.Owner).ValidateAsync(fixture.TenantId, fixture.Owner, imported.PackId, imported.VersionId, default)).Value!;
        Assert.False(validation.CanPublish);
        Assert.Contains(validation.Issues, issue => issue.Message.Contains("defined in both", StringComparison.Ordinal));
        Assert.False((await fixture.Commands(fixture.Owner).PublishAsync(fixture.TenantId, fixture.Owner, imported.PackId, imported.VersionId, default)).IsSuccess);

        // A pack that is not published cannot be imported, and a pack cannot import itself.
        var missing = await composer.ComposeAsync(fixture.TenantId, Guid.NewGuid(), Model([], [], "lonely", imports: ["nowhere"]), default);
        Assert.Contains("no published pack named 'nowhere'", Assert.Single(missing.Issues).Message, StringComparison.Ordinal);
        var draft = (await fixture.Commands(fixture.Owner).CreateDraftAsync(fixture.TenantId, fixture.Owner, withImport, default)).Value!;
        Assert.Equal(["people_base"], draft.Imports);
        Assert.Contains("itself", (await fixture.Commands(fixture.Owner).UpdateDraftAsync(fixture.TenantId, fixture.Owner, withImport, draft.Id,
            new(null, null, ["clinic"]), default)).Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Agents_read_several_packs_alike_and_refuse_conflicting_ones()
    {
        using var fixture = new OntologyServiceTests.Fixture();
        var visits = Visits();
        var clinic = await PublishAsync(fixture, Model([visits.Type], [visits.Binding], "clinic_main"));
        var people = await PublishAsync(fixture, Model([Person()], [PersonBinding()], "people"));
        var clash = await PublishAsync(fixture, Model([visits.Type with { DisplayName = "Other visit" }], [visits.Binding], "other_visits"));
        var agent = new AgentEntity { TenantId = fixture.TenantId, Name = "Clinic helper", CreatedByUserId = fixture.Owner };
        var scope = OntologyTestServices.Scope(fixture.Db, fixture.Owner);

        Assert.Null(await scope.ApplyAsync(agent, OntologyTestServices.Choose(clinic, people), fixture.Owner, default));
        Assert.Equal([clinic, people], agent.Ontologies.Select(item => item.PackId));
        var conflict = await scope.ApplyAsync(agent, OntologyTestServices.Choose(clinic, people, clash), fixture.Owner, default);
        Assert.Contains("defined in both", conflict!.Message, StringComparison.Ordinal);
        Assert.EndsWith("choose only one.", conflict.Message, StringComparison.Ordinal);
        Assert.Equal([clinic, people], agent.Ontologies.Select(item => item.PackId));
        Assert.Contains("only once", (await scope.ApplyAsync(agent, OntologyTestServices.Choose(clinic, clinic), fixture.Owner, default))!.Message,
            StringComparison.Ordinal);
        Assert.NotNull(await scope.ApplyAsync(agent, new AgentOntologyScopeRequest(null), fixture.Owner, default));
        var check = (await scope.CheckAsync(fixture.TenantId, fixture.Owner, OntologyTestServices.Choose(clinic, clash), default)).Value!;
        Assert.Contains(check.Issues, issue => issue.Contains("defined in both", StringComparison.Ordinal));
        // The check says nothing about packs the user cannot view.
        Assert.Empty((await scope.CheckAsync(fixture.TenantId, fixture.Outsider, OntologyTestServices.Choose(clinic, clash), default)).Value!.Issues);

        var context = (await OntologyTestServices.Context(fixture.Db).GetAsync(agent, default))!;
        Assert.Equal(people, context.Scope.PackOf("Person"));
        Assert.Equal(clinic, context.Scope.PackOf("Visit"));
        Assert.Equal(2, context.VersionIds.Count);
        Assert.Contains("## Ontology clinic_main", context.Text, StringComparison.Ordinal);
        Assert.Contains("## Ontology people", context.Text, StringComparison.Ordinal);

        // Reordering keeps the same entries.
        var ids = agent.Ontologies.Select(item => item.Id).Order().ToArray();
        Assert.Null(await scope.ApplyAsync(agent, OntologyTestServices.Choose(people, clinic), fixture.Owner, default));
        Assert.Equal(ids, agent.Ontologies.Select(item => item.Id).Order());
        Assert.Equal(0, agent.Ontologies.Single(item => item.PackId == people).Position);

        // Every pack page lists the agents that read it.
        fixture.Db.Add(agent);
        await fixture.Db.SaveChangesAsync();
        foreach (var pack in new[] { clinic, people })
            Assert.Equal(agent.Id, Assert.Single((await fixture.Queries(fixture.Owner).ListAgentsAsync(fixture.TenantId, fixture.Owner, pack, default)).Value!).Id);
        Assert.Equal(OntologyErrors.PackNotFound, (await fixture.Queries(fixture.Outsider).ListAgentsAsync(fixture.TenantId, fixture.Outsider, people, default)).Error);

        Assert.Null(await scope.ApplyAsync(agent, new AgentOntologyScopeRequest([]), fixture.Owner, default));
        Assert.Empty(agent.Ontologies);
    }

    [Fact]
    public async Task Actions_of_every_ontology_are_proposed_in_the_one_that_defines_them()
    {
        using var fixture = new OntologyServiceTests.Fixture();
        var people = await PublishAsync(fixture, Model([Person()], [PersonBinding()], "people_first"));
        var estimates = await fixture.PublishExampleAsync();
        var agent = new AgentEntity { TenantId = fixture.TenantId, Name = "Both", CreatedByUserId = fixture.Owner };
        var scope = OntologyTestServices.Scope(fixture.Db, fixture.Owner);
        Assert.Null(await scope.ApplyAsync(agent, OntologyTestServices.Choose(people, estimates), fixture.Owner, default));

        var context = (await OntologyTestServices.Context(fixture.Db).GetAsync(agent, default))!;
        Assert.Contains(context.Scope.Model.ActionTypes, action => action.ApiName == "addNote");
        Assert.Contains("- addNote", context.Text, StringComparison.Ordinal);
        Assert.Equal(estimates, context.Scope.ActionPack("addNote").PackId);
        Assert.Equal(context.VersionIds[1], context.Scope.ActionPack("addNote").VersionId);

        // The allow-list is per ontology: allowing none removes only that ontology's actions.
        Assert.Null(await scope.ApplyAsync(agent, new AgentOntologyScopeRequest(
            [new AgentOntologyRequest(people), new AgentOntologyRequest(estimates, null, [])]), fixture.Owner, default));
        Assert.Empty((await OntologyTestServices.Context(fixture.Db).GetAsync(agent, default))!.Scope.Model.ActionTypes);
    }

    [Fact]
    public void Ontologies_share_the_room_in_the_instructions()
    {
        Assert.Equal([100, 450, 450], OntologyPackContext.Share([100, 900, 800], 1000));
        Assert.Equal([10, 20], OntologyPackContext.Share([10, 20], 1000));
    }

    [Fact]
    public void Several_ontologies_get_more_room_than_one()
    {
        var template = Visits().Type;
        var types = Enumerable.Range(0, 44).Select(index => template with { ApiName = $"Type{index:00}", Description = new string('d', 280) }).ToList();
        var model = Model(types, [], "combined");
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        var origins = types.Select((type, index) => (Key: $"type:{type.ApiName}", Pack: index < 22 ? first : second))
            .ToDictionary(item => item.Key, item => item.Pack);

        var text = OntologyPackContext.ComposeMany(model,
            [new(first, "one", "One", null, 1, null), new(second, "two", "Two", null, 1, null)], origins);

        Assert.True(text.Text.Length > OntologyPackContext.MaxSummaryLength);
        Assert.Empty(text.TruncatedPackIds);
        Assert.All(types, type => Assert.Contains($"- {type.ApiName} (", text.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void Agent_versions_published_before_equal_ontologies_keep_their_behaviour()
    {
        Guid main = Guid.NewGuid(), version = Guid.NewGuid(), extra = Guid.NewGuid();
        var old = new AgentVersionSnapshot(null, [], main, version, ["addNote"], null, [extra]);
        Assert.Equal(
            [(main, (Guid?)version, "addNote"), (extra, null, "")],
            old.OntologyList().Select(item => (item.PackId, item.VersionId, string.Join(",", item.ActionTypes ?? ["*"]))));
        Assert.Empty(new AgentVersionSnapshot(null, [], null, null, null, null).OntologyList());
    }

    // Found in the live run: one pack chosen, and another chosen pack that imports it.
    [Fact]
    public async Task A_chosen_pack_may_import_another_chosen_pack()
    {
        using var fixture = new OntologyServiceTests.Fixture();
        var people = await PublishAsync(fixture, Model([Person()], [PersonBinding()], "people_main"));
        var visits = Visits();
        var clinic = await PublishAsync(fixture, Model([visits.Type], [visits.Binding], "clinic_extra", imports: ["people_main"], links: [VisitLink()]));
        foreach (var order in new[] { new[] { people, clinic }, [clinic, people] })
        {
            var agent = new AgentEntity { TenantId = fixture.TenantId, Name = "Both", CreatedByUserId = fixture.Owner };
            Assert.Null(await OntologyTestServices.Scope(fixture.Db, fixture.Owner).ApplyAsync(agent,
                OntologyTestServices.Choose(order), fixture.Owner, default));
            var context = (await OntologyTestServices.Context(fixture.Db).GetAsync(agent, default))!;
            Assert.Equal(people, context.Scope.PackOf("Person"));
            Assert.Equal(clinic, context.Scope.PackOf("Visit"));
            Assert.Single(context.Scope.Model.ObjectTypes, type => type.ApiName == "Person");
        }
    }

    [Fact]
    public async Task Sql_types_read_live_through_a_database_configured_for_the_tenant()
    {
        using var fixture = new OntologyServiceTests.Fixture();
        var (trip, tripBinding) = Trips();
        var packId = await PublishAsync(fixture, Model([trip], [tripBinding with { TenantField = null }], "rentals"));
        var reader = new FakeReader([["7", "7", "Rider One", 25L, 32500m]]);
        var catalog = new FakeCatalog(fixture.TenantId);
        var access = OntologyTestServices.Access(fixture.Db, Guid.Empty);
        var objects = new OntologyObjectService(new OntologyPackRepository(fixture.Db), new OntologyObjectRepository(fixture.Db), access, [],
            OntologyTestServices.Callers(fixture.Db, access), null, catalog, reader);

        var result = await objects.QueryAsync(fixture.TenantId, fixture.Owner, packId, new ObjectQueryRequest("Trip",
            [new ObjectFilterRequest("minutes", OntologyFilterOperator.GreaterOrEqual, JsonSerializer.SerializeToElement(20))]), default);

        var row = Assert.Single(result.Value!.Objects);
        Assert.Equal("7", row.PrimaryKey);
        Assert.Equal(25, row.Properties.GetProperty("minutes").GetInt64());
        Assert.Equal(32500m, row.Properties.GetProperty("fare").GetDecimal());
        Assert.Equal(OntologyBackingSourceKind.Sql, result.Value.Source);
        var (database, command) = Assert.Single(reader.Calls);
        Assert.Equal("bikes", database);
        Assert.DoesNotContain("tenant_id\")::text =", command.Sql, StringComparison.Ordinal);
        Assert.Equal("20", Assert.Single(command.Parameters).Value);

        // A live total returns no rows: the model is told the figure, not that nothing matched, and has nothing to cite.
        var totals = new OntologyObjectService(new OntologyPackRepository(fixture.Db), new OntologyObjectRepository(fixture.Db), access, [],
            OntologyTestServices.Callers(fixture.Db, access), null, catalog, new FakeReader([[null!, 3L, null!]]));
        var version = await new OntologyPackRepository(fixture.Db).GetLatestPublishedAsync(fixture.TenantId, packId, default);
        var scope = new OntologyObjectScope(fixture.TenantId, packId, version!.Id, OntologyModelCodec.FromVersion(version.Pack, version));
        var citations = new Lumora.Core.Application.Features.Ontology.Functions.OntologyCitationScope();
        var total = await new Lumora.Core.Application.Features.Ontology.Functions.ObjectsQueryFunction(totals).ExecuteAsync(
            new(fixture.TenantId, fixture.Owner, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), citations, null, scope),
            JsonDocument.Parse("""{"objectType":"Trip","aggregate":{"function":"count"}}""").RootElement, default);
        Assert.StartsWith("Aggregate of Trip:\n- (all): count 3", total.ModelContent);
        Assert.DoesNotContain("objects match", total.ModelContent, StringComparison.Ordinal);
        Assert.Contains("do not write a [S1]-style marker", total.ModelContent, StringComparison.Ordinal);
        Assert.Empty(citations.Citations);

        // Someone without access to the pack reads nothing; a tenant pack cannot read the shared app database.
        Assert.False((await objects.QueryAsync(fixture.TenantId, fixture.Outsider, packId, new ObjectQueryRequest("Trip"), default)).IsSuccess);
        var shared = await PublishAsync(fixture, Model([trip], [tripBinding with { Source = "app" }], "sneaky"));
        var refused = await objects.QueryAsync(fixture.TenantId, fixture.Owner, shared, new ObjectQueryRequest("Trip"), default);
        Assert.Contains("not available", refused.Error!.Message, StringComparison.Ordinal);
        Assert.Single(reader.Calls);
    }

    [Fact]
    public void A_database_schema_becomes_a_draft_pack()
    {
        var tables = new OntologyDatabaseTableResponse[]
        {
            new("rental", "area", [Column("area_id", "integer"), Column("area_name", "text")], ["area_id"], []),
            new("rental", "station", [Column("id", "integer"), Column("name", "text"), Column("opened", "date"), Column("area_id", "integer")],
                ["id"], [new("area_id", "rental", "area", "area_id")]),
            new("rental", "rider", [Column("rider_id", "integer"), Column("display_name", "text"), Column("password_hash", "text", true)], ["rider_id"], []),
            new("rental", "trip_rider", [Column("trip_id", "integer"), Column("rider_id", "integer")], ["trip_id", "rider_id"], []),
            // A key column named like its link (model_code), and two keys to the same table (start and end station).
            new("rental", "bike_model", [Column("model_code", "text"), Column("model_name", "text")], ["model_code"], []),
            new("rental", "bike", [Column("id", "integer"), Column("model_code", "text")], ["id"], [new("model_code", "rental", "bike_model", "model_code")]),
            new("rental", "trip", [Column("id", "integer"), Column("start_station_id", "integer"), Column("end_station_id", "integer")], ["id"],
                [new("start_station_id", "rental", "station", "id"), new("end_station_id", "rental", "station", "id")]),
        };
        var model = OntologyDatabasePackService.Generate(new("bikes_live", "Bikes live"), "bikes", tables);

        Assert.Equal(["Area", "Bike", "BikeModel", "Rider", "Station", "Trip", "TripRider"], model.ObjectTypes.Select(type => type.ApiName).Order());
        Assert.Equal(("bike_model", "bikes"), model.LinkTypes.Where(item => item.Target.ObjectType == "Bike").Select(item => (item.Target.ApiName, item.Source.ApiName)).Single());
        Assert.Equal(["trips", "trips_by_end_station"], model.LinkTypes.Where(item => item.Source.ObjectType == "Station")
            .Select(item => item.Source.ApiName).Order());
        var rider = model.ObjectTypes.Single(type => type.ApiName == "Rider");
        Assert.DoesNotContain(rider.Properties, property => property.ApiName.Contains("password", StringComparison.Ordinal));
        Assert.Equal("display_name", rider.TitleProperty);
        Assert.Equal("SELECT \"rider_id\", \"display_name\" FROM \"rental\".\"rider\"", model.Datasources.Single(item => item.ObjectType == "Rider").SqlSources![0].Query);
        var link = model.LinkTypes.Single(item => item.Source.ObjectType == "Area");
        Assert.Equal(("Area", "Station", "area_id", "area"), (link.Source.ObjectType, link.Target.ObjectType, link.ForeignKeyProperty, link.Target.ApiName));
        Assert.Equal("trip_id/rider_id", model.Datasources.Single(item => item.ObjectType == "TripRider").PrimaryKeyField);
        Assert.Equal(OntologyBaseType.Date, model.ObjectTypes.Single(type => type.ApiName == "Station").Properties.Single(p => p.ApiName == "opened").BaseType);
        Assert.DoesNotContain(OntologyModelValidator.Validate(model, new HashSet<string>()), issue => issue.Severity == OntologyIssueSeverity.Error);
    }

    // ---- helpers ----

    // The registrations Core makes in AddLumoraCore, in the same order.
    internal static IReadOnlyList<OntologySystemPackRegistration> CoreRegistrations()
    {
        var assembly = typeof(OntologySqlReader).Assembly;
        OntologySystemPackRegistration Pack(string apiName, string file, IReadOnlyDictionary<string, string>? personal = null) =>
            new(apiName, apiName, null, () => OntologySystemPackServiceCollectionExtensions.ReadResource(assembly, $"{file}.ttl"),
                () => OntologySystemPackServiceCollectionExtensions.ReadResource(assembly, $"{file}.r2rml.ttl"), OntologySystemPacks.AppDatabase, personal);
        return [Pack("lumora_core", "lumora-core"), Pack("lumora_billing", "lumora-billing"), Pack("lumora_ai", "lumora-ai"),
            Pack("lumora_support", "lumora-support"), Pack("lumora_operations", "lumora-operations", new Dictionary<string, string> { ["Notification"] = "UserId" })];
    }

    internal static OntologySystemPackRegistration CoreRegistration(Func<string, string>? change = null)
    {
        var assembly = typeof(OntologySqlReader).Assembly;
        return new("lumora_core", "Lumora people", null,
            () => (change ?? (text => text))(OntologySystemPackServiceCollectionExtensions.ReadResource(assembly, "lumora-core.ttl")),
            () => OntologySystemPackServiceCollectionExtensions.ReadResource(assembly, "lumora-core.r2rml.ttl"), OntologySystemPacks.AppDatabase);
    }

    private static OntologySystemPackRegistration ProductRegistration() => new("sample_product", "Sample product", null, () => """
        @prefix rdfs: <http://www.w3.org/2000/01/rdf-schema#> .
        @prefix owl: <http://www.w3.org/2002/07/owl#> .
        @prefix xsd: <http://www.w3.org/2001/XMLSchema#> .
        <https://example.test/product> a owl:Ontology ; rdfs:label "Sample product"@en ; owl:imports <https://lumora.app/ontology/core> .
        <https://example.test/product/Visit> a owl:Class ; rdfs:label "Visit"@en .
        <https://example.test/product/Visit/visit_id> a owl:DatatypeProperty ; rdfs:domain <https://example.test/product/Visit> ; rdfs:range xsd:string .
        <https://example.test/product/Visit/member> a owl:ObjectProperty ; rdfs:domain <https://example.test/product/Visit> ;
          rdfs:range <https://lumora.app/ontology/core/Member> .
        """, () => """
        @prefix rr: <http://www.w3.org/ns/r2rml#> .
        @prefix lumora: <https://lumora.app/ns/mapping#> .
        <https://example.test/product/mapping/VisitMap> a rr:TriplesMap ; lumora:tenantColumn "TenantId" ;
          rr:logicalTable [ rr:sqlQuery "SELECT v.\"TenantId\", v.\"Id\", v.\"UserId\" FROM \"Visits\" v" ] ;
          rr:subjectMap [ rr:template "https://example.test/visit/{Id}" ; rr:class <https://example.test/product/Visit> ] ;
          rr:predicateObjectMap [ rr:predicate <https://example.test/product/Visit/visit_id> ; rr:objectMap [ rr:column "Id" ] ] ;
          rr:predicateObjectMap [ rr:predicate <https://example.test/product/Visit/member> ;
            rr:objectMap [ rr:template "https://lumora.app/member/{UserId}" ; rr:termType rr:IRI ] ] .
        """, OntologySystemPacks.AppDatabase);

    // Every alias."Column" in a mapping query must be a column of the table that alias names in the EF model.
    internal static void AssertMappingsMatch(OntologyModel model, Microsoft.EntityFrameworkCore.Metadata.IModel efModel)
    {
        var tables = efModel.GetEntityTypes().Where(type => type.GetTableName() is not null)
            .GroupBy(type => type.GetTableName()!)
            .ToDictionary(group => group.Key, group => group.SelectMany(type => type.GetProperties()).Select(property => property.GetColumnName())
                .ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var binding in model.Datasources)
            foreach (var source in binding.SqlSources ?? [])
            {
                var aliases = Regex.Matches(source.Query, "(?:FROM|JOIN)\\s+\"(\\w+)\"\\s+(\\w+)")
                    .ToDictionary(match => match.Groups[2].Value, match => match.Groups[1].Value);
                Assert.NotEmpty(aliases);
                foreach (var table in aliases.Values) Assert.True(tables.ContainsKey(table), $"{binding.ObjectType}: no table \"{table}\" in the EF model.");
                foreach (Match column in Regex.Matches(source.Query, "\\b(\\w+)\\.\"(\\w+)\""))
                {
                    var table = aliases[column.Groups[1].Value];
                    Assert.True(tables[table].Contains(column.Groups[2].Value), $"{binding.ObjectType}: \"{table}\" has no column \"{column.Groups[2].Value}\".");
                }
            }
    }

    private static OntologyDatabaseColumnResponse Column(string name, string type, bool sensitive = false) => new(name, type, true, sensitive);

    private static (ObjectTypeDefinition Type, DatasourceBindingDefinition Binding) Trips() => (
        new ObjectTypeDefinition("Trip", "Trip", null, null, "trip_id", "trip_id",
        [
            new("trip_id", "Trip", BaseType: OntologyBaseType.String, IsRequired: true),
            new("rider", "Rider", BaseType: OntologyBaseType.String),
            new("minutes", "Minutes", BaseType: OntologyBaseType.Integer),
            new("fare", "Fare", BaseType: OntologyBaseType.Decimal)
        ]),
        new DatasourceBindingDefinition("Trip", OntologyBackingSourceKind.Sql, "bikes", "trip_id",
        [
            new("trip_id", "trip_id"), new("rider", "rider"), new("minutes", "minutes"), new("amount", "fare", SourceName: "payments")
        ], SqlSources:
        [
            new("trips", "SELECT trip_id, rider, minutes, tenant_id FROM rental.trip", ["trip_id"]),
            new("payments", "SELECT trip_id, amount FROM rental.payment", ["trip_id"])
        ], TenantField: "tenant_id"));

    private static ObjectTypeDefinition Person() => new("Person", "Person", null, null, "person_id", "name",
        [new("person_id", "Person", BaseType: OntologyBaseType.String, IsRequired: true), new("name", "Name", BaseType: OntologyBaseType.String)]);

    private static DatasourceBindingDefinition PersonBinding() => new("Person", OntologyBackingSourceKind.Sql, "bikes", "id",
        [new("id", "person_id"), new("name", "name")], SqlSources: [new("people", "SELECT id, name FROM people", ["id"])]);

    private static (ObjectTypeDefinition Type, DatasourceBindingDefinition Binding) Visits() => (
        new ObjectTypeDefinition("Visit", "Visit", null, null, "visit_id", "visit_id",
            [new("visit_id", "Visit", BaseType: OntologyBaseType.String, IsRequired: true), new("person_id", "Person", BaseType: OntologyBaseType.String)]),
        new DatasourceBindingDefinition("Visit", OntologyBackingSourceKind.Sql, "bikes", "id",
            [new("id", "visit_id"), new("person_id", "person_id")], SqlSources: [new("visits", "SELECT id, person_id FROM visits", ["id"])]));

    private static LinkTypeDefinition VisitLink() => new("Visit_person", null, OntologyLinkCardinality.OneToMany,
        new LinkSideDefinition("Person", "visits", "Visits"), new LinkSideDefinition("Visit", "person", "Person"), "person_id");

    private static OntologyModel Model(IReadOnlyList<ObjectTypeDefinition> types, IReadOnlyList<DatasourceBindingDefinition> bindings,
        string apiName = "sample", IReadOnlyList<string>? imports = null, IReadOnlyList<LinkTypeDefinition>? links = null) =>
        new(new OntologyPackHeader(apiName, apiName), null, [], types, links ?? [], [], [], bindings, Imports: imports);

    private static JsonElement File(OntologyModel model) =>
        JsonSerializer.SerializeToElement(OntologyModelCodec.ToFile(model), OntologyJson.Options);

    [Fact]
    public void Without_its_own_login_the_product_database_is_read_through_the_product_connection_and_only_by_system_packs()
    {
        var tenant = Guid.NewGuid();
        static OntologyDatabaseCatalog Catalog(Dictionary<string, string?> settings)
        {
            var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var options = new OntologyDatabaseOptions();
            // As AddLumoraCore configures it.
            Microsoft.Extensions.Configuration.ConfigurationBinder.Bind(configuration.GetSection(OntologyDatabaseOptions.SectionName), options.Databases);
            options.UseProductDatabase(OntologySystemPacks.AppDatabase,
                Microsoft.Extensions.Configuration.ConfigurationExtensions.GetConnectionString(configuration, "Postgres"));
            return new OntologyDatabaseCatalog(Microsoft.Extensions.Options.Options.Create(options));
        }

        var fallback = Catalog(new() { ["ConnectionStrings:Postgres"] = "Host=product" });
        var app = fallback.Resolve(tenant, OntologySystemPacks.AppDatabase, systemPack: true);
        Assert.True(app.IsSuccess, app.Error?.Message);
        Assert.Equal("Host=product", app.Value!.ConnectionString);
        Assert.True(app.Value.Shared);
        Assert.False(fallback.Resolve(tenant, OntologySystemPacks.AppDatabase, systemPack: false).IsSuccess);
        Assert.Empty(fallback.ListFor(tenant));

        // Its own read-only login wins, and it is shared even when the setting forgets to say so.
        var own = Catalog(new()
        {
            ["ConnectionStrings:Postgres"] = "Host=product",
            ["OntologyDatabases:app:ConnectionString"] = "Host=replica;Username=ontology_reader"
        }).Resolve(tenant, OntologySystemPacks.AppDatabase, systemPack: true);
        Assert.True(own.IsSuccess, own.Error?.Message);
        Assert.Equal("Host=replica;Username=ontology_reader", own.Value!.ConnectionString);

        Assert.False(Catalog(new()).Resolve(tenant, OntologySystemPacks.AppDatabase, systemPack: true).IsSuccess);
    }

    private static async Task<Guid> PublishAsync(OntologyServiceTests.Fixture fixture, OntologyModel model)
    {
        var imported = (await fixture.Commands(fixture.Owner).ImportAsync(fixture.TenantId, fixture.Owner, new(File(model)), default)).Value!;
        var published = await fixture.Commands(fixture.Owner).PublishAsync(fixture.TenantId, fixture.Owner, imported.PackId, imported.VersionId, default);
        Assert.True(published.IsSuccess, published.Error?.Message);
        return imported.PackId;
    }

    private sealed class FakeCatalog(Guid tenantId) : IOntologyDatabaseCatalog
    {
        public IReadOnlyList<OntologyDatabaseSummary> ListFor(Guid tenant) => tenant == tenantId ? [new("bikes", null)] : [];

        public Result<OntologyDatabase> Resolve(Guid tenant, string name, bool systemPack) =>
            name == "bikes" && tenant == tenantId ? Result<OntologyDatabase>.Success(new("bikes", "Host=unused", false, null))
            : name == "app" && systemPack ? Result<OntologyDatabase>.Success(new("app", "Host=unused", true, null))
            : Result<OntologyDatabase>.Failure(OntologyEngineErrors.Invalid($"The database '{name}' is not available to this organization."));
    }

    private sealed class FakeReader(IReadOnlyList<object?[]> rows) : IOntologySqlReader
    {
        public List<(string Database, OntologySqlCommand Command)> Calls { get; } = [];

        public Task<Result<IReadOnlyList<object?[]>>> ReadAsync(OntologyDatabase database, OntologySqlCommand command, CancellationToken cancellationToken)
        {
            Calls.Add((database.Name, command));
            return Task.FromResult(Result<IReadOnlyList<object?[]>>.Success(rows));
        }

        public Task<Result<IReadOnlyList<string>>> ProbeAsync(OntologyDatabase database, string query, CancellationToken cancellationToken) =>
            Task.FromResult(Result<IReadOnlyList<string>>.Success([]));

        public Task<Result<IReadOnlyList<OntologyDatabaseTable>>> ReadSchemaAsync(OntologyDatabase database, CancellationToken cancellationToken) =>
            Task.FromResult(Result<IReadOnlyList<OntologyDatabaseTable>>.Success([]));
    }
}
