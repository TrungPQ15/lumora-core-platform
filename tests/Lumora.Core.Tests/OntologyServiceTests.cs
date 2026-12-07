using Lumora.Core.Infrastructure.Persistence;
using System.Reflection;
using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Agents.Validators;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class OntologyServiceTests
{
    [Fact]
    public async Task Packs_are_created_by_editors_and_hidden_from_outsiders()
    {
        using var fixture = new Fixture();

        var created = await fixture.Commands(fixture.Editor).CreateAsync(fixture.TenantId, fixture.Editor,
            new("Estimates_Demo", "Estimate management", Groups: ["Estimates", "Estimates"]), default);

        Assert.True(created.IsSuccess);
        var pack = created.Value!;
        var draft = Assert.Single(pack.Versions);
        Assert.Equal((1, OntologyPackVersionStatus.Draft), (draft.Number, draft.Status));
        Assert.Equal(["Estimates"], pack.Groups);
        // The creator owns the pack: every permission, so the Owner role (P13-D2, P15-D3).
        Assert.Equal((OntologyRole.Owner, true, true, true, true, true), (pack.Access.Role, pack.Access.CanEdit, pack.Access.CanPublish,
            pack.Access.IsOwner, pack.Access.CanDelete, pack.Access.CanShare));
        Assert.Equal(OntologyErrors.CreateDenied, (await fixture.Commands(fixture.Viewer).CreateAsync(fixture.TenantId, fixture.Viewer,
            new("Another", "Another"), default)).Error);
        Assert.Equal(OntologyErrors.PackApiNameExists, (await fixture.Commands(fixture.Owner).CreateAsync(fixture.TenantId, fixture.Owner,
            new("Estimates_Demo", "Copy"), default)).Error);
        Assert.Equal(ErrorType.Validation, (await fixture.Commands(fixture.Owner).CreateAsync(fixture.TenantId, fixture.Owner,
            new("bad name!", "Bad"), default)).Error!.Type);
        Assert.Equal(OntologyErrors.PackNotFound, (await fixture.Queries(fixture.Outsider).GetAsync(fixture.TenantId, fixture.Outsider, pack.Id, default)).Error);
        Assert.Empty((await fixture.Queries(fixture.Outsider).ListAsync(fixture.TenantId, fixture.Outsider, default)).Value!);
    }

    [Fact]
    public async Task Drafts_are_edited_per_definition_validated_and_published_by_owners()
    {
        using var fixture = new Fixture();
        var editor = fixture.Commands(fixture.Editor);
        var pack = (await editor.CreateAsync(fixture.TenantId, fixture.Editor, new("Projects", "Projects"), default)).Value!;
        var draftId = pack.Versions[0].Id;
        var example = OntologyLanguageTests.ExampleModel();

        // A shape error is refused with its path; a valid object type is stored.
        var broken = Body(example.ObjectTypes[1] with { PrimaryKeyProperty = "missing" });
        var refused = await editor.UpsertDefinitionAsync(fixture.TenantId, fixture.Editor, pack.Id, draftId,
            OntologyDefinitionKind.ObjectType, "estimateProject", broken, default);
        Assert.Contains("objectTypes.estimateProject.primaryKeyProperty", refused.Error!.Message);
        var saved = await editor.UpsertDefinitionAsync(fixture.TenantId, fixture.Editor, pack.Id, draftId,
            OntologyDefinitionKind.ObjectType, "estimateProject", Body(example.ObjectTypes[1]), default);
        Assert.Equal("estimateProject", Assert.Single(saved.Value!.Definitions.ObjectTypes).ApiName);

        // It references value types that do not exist yet: reported by validate, enforced by publish.
        var validation = (await fixture.Queries(fixture.Viewer).ValidateAsync(fixture.TenantId, fixture.Viewer, pack.Id, draftId, default)).Value!;
        Assert.False(validation.CanPublish);
        Assert.Contains(validation.Issues, issue => issue.Path == "objectTypes.estimateProject.properties.status.valueType");
        // Publishing needs ONTO_PUBLISH: a Viewer is refused (the Editor created the pack and owns it, Phase 13).
        Assert.Equal(OntologyErrors.AccessDenied,
            (await fixture.Commands(fixture.Viewer).PublishAsync(fixture.TenantId, fixture.Viewer, pack.Id, draftId, default)).Error);
        var owner = fixture.Commands(fixture.Owner);
        Assert.Contains("validation error", (await owner.PublishAsync(fixture.TenantId, fixture.Owner, pack.Id, draftId, default)).Error!.Message);

        foreach (var valueType in example.ValueTypes)
            Assert.True((await editor.UpsertDefinitionAsync(fixture.TenantId, fixture.Editor, pack.Id, draftId,
                OntologyDefinitionKind.ValueType, valueType.ApiName, Body(valueType), default)).IsSuccess);
        // Rename through the body; the old name disappears.
        var renamed = await editor.UpsertDefinitionAsync(fixture.TenantId, fixture.Editor, pack.Id, draftId,
            OntologyDefinitionKind.ValueType, "jpyAmount", Body(example.ValueTypes[0] with { ApiName = "yenAmount" }), default);
        Assert.Equal(["estimateStatus", "officeCode", "yenAmount"], renamed.Value!.Definitions.ValueTypes.Select(item => item.ApiName));
        Assert.Equal(OntologyErrors.DefinitionExists, (await editor.UpsertDefinitionAsync(fixture.TenantId, fixture.Editor, pack.Id, draftId,
            OntologyDefinitionKind.ValueType, "yenAmount", Body(example.ValueTypes[1] with { ApiName = "officeCode" }), default)).Error);
        Assert.True((await editor.DeleteDefinitionAsync(fixture.TenantId, fixture.Editor, pack.Id, draftId,
            OntologyDefinitionKind.ValueType, "yenAmount", default)).IsSuccess);
        Assert.True((await editor.UpdateDraftAsync(fixture.TenantId, fixture.Editor, pack.Id, draftId,
            new("# Spec\nWin rate = Won / (Won + Lost).", "First cut"), default)).IsSuccess);

        var published = await owner.PublishAsync(fixture.TenantId, fixture.Owner, pack.Id, draftId, default);
        Assert.True(published.IsSuccess, published.Error?.Message);
        Assert.Equal(OntologyPackVersionStatus.Published, published.Value!.Status);
        Assert.Equal(64, published.Value.ContentHash!.Length);
        Assert.Equal(OntologyErrors.VersionNotDraft, (await editor.DeleteDefinitionAsync(fixture.TenantId, fixture.Editor, pack.Id, draftId,
            OntologyDefinitionKind.ValueType, "officeCode", default)).Error);
        Assert.Contains(fixture.Audit, entry => entry.Action == "OntologyVersionPublished");

        // A new draft copies the published content; only one draft at a time; a draft can be discarded.
        var second = (await editor.CreateDraftAsync(fixture.TenantId, fixture.Editor, pack.Id, default)).Value!;
        Assert.Equal(2, second.Number);
        Assert.Equal(Json(published.Value.Definitions), Json(second.Definitions));
        Assert.Equal("# Spec\nWin rate = Won / (Won + Lost).", second.OperationalSpec);
        Assert.Equal(OntologyErrors.DraftExists, (await editor.CreateDraftAsync(fixture.TenantId, fixture.Editor, pack.Id, default)).Error);
        Assert.True((await editor.DiscardDraftAsync(fixture.TenantId, fixture.Editor, pack.Id, second.Id, default)).IsSuccess);
        Assert.Single((await fixture.Queries(fixture.Viewer).GetAsync(fixture.TenantId, fixture.Viewer, pack.Id, default)).Value!.Versions);
    }

    [Fact]
    public async Task Import_creates_drafts_and_export_round_trips()
    {
        using var fixture = new Fixture();
        var editor = fixture.Commands(fixture.Editor);

        var imported = await editor.ImportAsync(fixture.TenantId, fixture.Editor,
            new(OntologyLanguageTests.ExampleFile()), default);

        Assert.True(imported.IsSuccess, imported.Error?.Message);
        Assert.True(imported.Value!.CreatedPack);
        Assert.Equal(1, imported.Value.Number);
        Assert.True(imported.Value.Validation.CanPublish);
        var version = (await fixture.Queries(fixture.Viewer).GetVersionAsync(
            fixture.TenantId, fixture.Viewer, imported.Value.PackId, imported.Value.VersionId, default)).Value!;
        Assert.Equal(19, version.Definitions.ValueTypes.Count + version.Definitions.ObjectTypes.Count + version.Definitions.LinkTypes.Count +
            version.Definitions.ActionTypes.Count + version.Definitions.Functions.Count + version.Definitions.Datasources.Count);
        Assert.Equal(OntologyErrors.DraftExists, (await editor.ImportAsync(fixture.TenantId, fixture.Editor,
            new(OntologyLanguageTests.ExampleFile()), default)).Error);
        // A second import of the same pack, even by an administrator, waits for the open draft.
        Assert.Equal(OntologyErrors.DraftExists, (await fixture.Commands(fixture.Admin, Permissions.Ontology.Manage).ImportAsync(
            fixture.TenantId, fixture.Admin, new(OntologyLanguageTests.ExampleFile()), default)).Error);

        var published = await fixture.Commands(fixture.Owner).PublishAsync(
            fixture.TenantId, fixture.Owner, imported.Value.PackId, imported.Value.VersionId, default);
        Assert.True(published.IsSuccess);
        var exported = (await fixture.Queries(fixture.Viewer).ExportAsync(
            fixture.TenantId, fixture.Viewer, imported.Value.PackId, imported.Value.VersionId, default)).Value!;
        Assert.Equal(published.Value!.ContentHash,
            OntologyModelCodec.ContentHash(OntologyModelCodec.FromFile(JsonDocument.Parse(exported).RootElement, null, out _)!));

        // Re-importing with a mapping file makes version 2 of the same pack.
        var second = await editor.ImportAsync(fixture.TenantId, fixture.Editor, new(OntologyLanguageTests.ExampleFile(), OntologyLanguageTests.ExampleFile("estimates-demo.mapping.json")), default);
        Assert.Equal((false, 2), (second.Value!.CreatedPack, second.Value.Number));

        // Structural errors block an import; nothing is stored.
        var duplicate = JsonDocument.Parse(OntologyLanguageTests.ExampleFile().GetRawText()
            .Replace("\"apiName\": \"estimateLine\"", "\"apiName\": \"office\"", StringComparison.Ordinal)
            .Replace("Estimates_Demo", "Ontology_dup", StringComparison.Ordinal)).RootElement;
        var blocked = await editor.ImportAsync(fixture.TenantId, fixture.Editor, new(duplicate), default);
        Assert.Contains("objectTypes.office", blocked.Error!.Message);
        Assert.Single((await fixture.Queries(fixture.Viewer).ListAsync(fixture.TenantId, fixture.Viewer, default)).Value!);
    }

    [Fact]
    public async Task Only_published_active_visible_packs_are_selectable()
    {
        using var fixture = new Fixture();
        var packId = await fixture.PublishExampleAsync();
        var draftOnly = (await fixture.Commands(fixture.Editor).CreateAsync(fixture.TenantId, fixture.Editor,
            new("DraftOnly", "Draft only"), default)).Value!;

        var selectable = (await fixture.Queries(fixture.Viewer).ListSelectableAsync(fixture.TenantId, fixture.Viewer, default)).Value!;

        var pack = Assert.Single(selectable);
        Assert.Equal(packId, pack.PackId);
        Assert.Equal(1, Assert.Single(pack.PublishedVersions).Number);
        Assert.DoesNotContain(selectable, item => item.PackId == draftOnly.Id);
        Assert.Empty((await fixture.Queries(fixture.Outsider).ListSelectableAsync(fixture.TenantId, fixture.Outsider, default)).Value!);

        // Archiving needs ONTO_DELETE: a Viewer is refused (the Editor imported the pack and owns it).
        Assert.Equal(OntologyErrors.AccessDenied, (await fixture.Commands(fixture.Viewer).ArchiveAsync(fixture.TenantId, fixture.Viewer, packId, default)).Error);
        Assert.True((await fixture.Commands(fixture.Owner).ArchiveAsync(fixture.TenantId, fixture.Owner, packId, default)).IsSuccess);
        Assert.Empty((await fixture.Queries(fixture.Viewer).ListSelectableAsync(fixture.TenantId, fixture.Viewer, default)).Value!);
        Assert.Equal(OntologyErrors.PackArchived, (await fixture.Commands(fixture.Editor).CreateDraftAsync(fixture.TenantId, fixture.Editor, packId, default)).Error);
    }

    [Fact]
    public async Task The_runtime_reuses_a_published_versions_model_until_the_pack_changes()
    {
        using var fixture = new Fixture();
        var packId = await fixture.PublishExampleAsync();
        var cache = new Lumora.Core.Application.Features.Agents.Runtime.OntologyModelCache();
        var provider = new Lumora.Core.Application.Features.Agents.Runtime.AgentOntologyContextProvider(
            new OntologyPackRepository(fixture.Db), cache, NullLogger<Lumora.Core.Application.Features.Agents.Runtime.AgentOntologyContextProvider>.Instance);
        var agent = OntologyTestServices.Use(new AgentEntity { TenantId = fixture.TenantId, Name = "Estimator" }, packId);

        var first = await provider.GetAsync(agent, default);
        var second = await provider.GetAsync(agent, default);

        Assert.Same(first!.Scope.Model, second!.Scope.Model);
        Assert.Equal(1, cache.Count);
        Assert.Equal(first.Text, second.Text);
        // A renamed pack is read again, so the summary names it correctly.
        var pack = await fixture.Db.OntologyPack.SingleAsync(item => item.Id == packId);
        pack.DisplayName = "Estimates (renamed)";
        pack.UpdatedAt = DateTime.UtcNow.AddSeconds(1);
        await fixture.Db.SaveChangesAsync();
        var renamed = await provider.GetAsync(agent, default);
        Assert.NotSame(first.Scope.Model, renamed!.Scope.Model);
        Assert.Contains("Estimates (renamed)", renamed.Text);
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public async Task Agents_limit_the_action_types_they_may_propose_and_the_runtime_offers_only_those()
    {
        using var fixture = new Fixture();
        var packId = await fixture.PublishExampleAsync();
        var model = new AiModelDeploymentEntity
        {
            Type = AiModelType.Chat,
            DisplayName = "Model",
            ModelName = "model",
            DeploymentName = "model",
            IsEnabled = true,
            IsVisibleToAdmins = true
        };
        fixture.Db.Add(model);
        await fixture.Db.SaveChangesAsync();
        AgentCommandService Agents(Guid user) => new(new AgentRepository(fixture.Db), new AiModelDeploymentRepository(fixture.Db),
            new UnitOfWork(fixture.Db), new CreateAgentCommandValidator(), new UpdateAgentCommandValidator(),
            new ArchiveAgentCommandValidator(), new PublishAgentCommandValidator(), OntologyTestServices.Scope(fixture.Db, user));

        var created = await Agents(fixture.Viewer).CreateAsync(new(fixture.TenantId, fixture.Viewer, "Estimator", null,
            null, null, [new AgentDeploymentModelRequest(model.Id, true)],
            Ontology: One(packId, null, "addNote", "submitEstimate")), default);
        Assert.True(created.IsSuccess, created.Error?.Message);
        Assert.Equal(["addNote", "submitEstimate"], Assert.Single(created.Value!.Ontology!.Packs).ActionTypes);
        UpdateAgentCommand Update(Guid user, AgentOntologyScopeRequest scope) => new(created.Value.Id, fixture.TenantId, "Estimator", null,
            null, null, Ontology: scope, ActorUserId: user);

        Assert.Contains("'publishEverything' is not an action type",
            (await Agents(fixture.Viewer).UpdateAsync(Update(fixture.Viewer, One(packId, null, "publishEverything")), default)).Error!.Message);
        Assert.Equal(OntologyErrors.PackNotFound,
            (await Agents(fixture.Outsider).UpdateAsync(Update(fixture.Outsider, One(packId, null, "addNote")), default)).Error);
        // Someone who cannot view the pack keeps an unchanged allow-list while editing other fields.
        Assert.True((await Agents(fixture.Outsider).UpdateAsync(Update(fixture.Outsider, One(packId, null, "submitEstimate", "addNote")), default)).IsSuccess);
        var narrowed = await Agents(fixture.Viewer).UpdateAsync(Update(fixture.Viewer, One(packId, null, "addNote")), default);
        Assert.Equal(["addNote"], Assert.Single(narrowed.Value!.Ontology!.Packs).ActionTypes);

        // The runtime offers only the allowed action types, and proposing another one is refused.
        fixture.Db.ChangeTracker.Clear();
        var agent = await fixture.Db.Agent.AsNoTracking().Include(item => item.Ontologies).SingleAsync(item => item.Id == created.Value.Id);
        var context = await OntologyTestServices.Context(fixture.Db).GetAsync(agent, default);
        Assert.Equal(["addNote"], context!.Scope.Model.ActionTypes.Select(action => action.ApiName));
        Assert.Contains("- addNote", context.Text);
        Assert.DoesNotContain("- submitEstimate", context.Text);
        var refused = await OntologyTestServices.Actions(fixture.Db).ProposeAsync(context.Scope, fixture.Owner,
            new Lumora.Core.Application.Features.Ontology.Actions.ActionProposalOrigin(agent.Id, null, null), "submitEstimate",
            System.Text.Json.JsonSerializer.SerializeToElement(new { project = "P-301" }), default);
        Assert.Contains("not an action type this agent may propose. Actions: addNote", refused.Error!.Message);

        var all = await Agents(fixture.Viewer).UpdateAsync(Update(fixture.Viewer, One(packId)), default);
        Assert.Null(Assert.Single(all.Value!.Ontology!.Packs).ActionTypes);
    }

    [Fact]
    public async Task Agents_select_published_packs_their_editor_can_see_and_keep_unchanged_selections()
    {
        using var fixture = new Fixture();
        var packId = await fixture.PublishExampleAsync();
        var pack = await fixture.Db.OntologyPack.Include(item => item.Versions).SingleAsync(item => item.Id == packId);
        var versionId = pack.Versions.Single().Id;
        var model = new AiModelDeploymentEntity
        {
            Type = AiModelType.Chat,
            DisplayName = "Model",
            ModelName = "model",
            DeploymentName = "model",
            IsEnabled = true,
            IsVisibleToAdmins = true
        };
        fixture.Db.Add(model);
        await fixture.Db.SaveChangesAsync();
        AgentCommandService Agents(Guid user) => new(new AgentRepository(fixture.Db), new AiModelDeploymentRepository(fixture.Db),
            new UnitOfWork(fixture.Db), new CreateAgentCommandValidator(), new UpdateAgentCommandValidator(),
            new ArchiveAgentCommandValidator(), new PublishAgentCommandValidator(), OntologyTestServices.Scope(fixture.Db, user));
        CreateAgentCommand Create(Guid user, AgentOntologyScopeRequest? scope) => new(fixture.TenantId, user, $"Estimator {Guid.NewGuid():N}",
            null, null, null, [new AgentDeploymentModelRequest(model.Id, true)], Ontology: scope);

        var latest = await Agents(fixture.Viewer).CreateAsync(Create(fixture.Viewer, One(packId)), default);
        Assert.True(latest.IsSuccess, latest.Error?.Message);
        Assert.Equal(new AgentOntologyResponse(packId, "Estimates_Demo", "Estimate management", null, null), Assert.Single(latest.Value!.Ontology!.Packs));
        var pinned = await Agents(fixture.Viewer).CreateAsync(Create(fixture.Viewer, One(packId, versionId)), default);
        Assert.Equal(1, Assert.Single(pinned.Value!.Ontology!.Packs).VersionNumber);
        Assert.Equal(OntologyErrors.PackNotFound, (await Agents(fixture.Outsider).CreateAsync(Create(fixture.Outsider, One(packId)), default)).Error);
        Assert.Equal(OntologyErrors.VersionNotFound, (await Agents(fixture.Viewer).CreateAsync(Create(fixture.Viewer, One(packId, Guid.NewGuid())), default)).Error);

        var draftPack = (await fixture.Commands(fixture.Editor).CreateAsync(fixture.TenantId, fixture.Editor,
            new("Unpublished", "Unpublished"), default)).Value!;
        Assert.Equal(OntologyErrors.NoPublishedVersion, (await Agents(fixture.Viewer).CreateAsync(Create(fixture.Viewer, One(draftPack.Id)), default)).Error);
        Assert.Equal(OntologyErrors.VersionNotPublished, (await Agents(fixture.Viewer).CreateAsync(
            Create(fixture.Viewer, One(draftPack.Id, draftPack.Versions[0].Id)), default)).Error);

        // An editor who cannot view the pack may still edit other fields; the selection is kept.
        var agentId = latest.Value.Id;
        UpdateAgentCommand Update(Guid user, AgentOntologyScopeRequest? scope) => new(agentId, fixture.TenantId, latest.Value.Name, "Edited",
            null, null, Ontology: scope, ActorUserId: user);
        var kept = await Agents(fixture.Outsider).UpdateAsync(Update(fixture.Outsider, One(packId)), default);
        Assert.Equal(packId, Assert.Single(kept.Value!.Ontology!.Packs).PackId);
        Assert.Equal(OntologyErrors.PackNotFound, (await Agents(fixture.Outsider).UpdateAsync(Update(fixture.Outsider, One(packId, versionId)), default)).Error);
        var cleared = await Agents(fixture.Outsider).UpdateAsync(Update(fixture.Outsider, new([])), default);
        Assert.Null(cleared.Value!.Ontology);
    }

    private static AgentOntologyScopeRequest One(Guid packId, Guid? versionId = null, params string[] actions) =>
        new([new AgentOntologyRequest(packId, versionId, actions.Length == 0 ? null : actions)]);

    internal sealed class Fixture : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create(ignoreTransactions: true);
        public Guid TenantId { get; } = Guid.NewGuid();
        public Guid Owner { get; } = Guid.NewGuid();
        public Guid Editor { get; } = Guid.NewGuid();
        public Guid Viewer { get; } = Guid.NewGuid();
        public Guid Outsider { get; } = Guid.NewGuid();
        public Guid Admin { get; } = Guid.NewGuid();
        public List<AuditLogEntry> Audit { get; } = [];

        public Fixture()
        {
            foreach (var user in new[] { Owner, Editor, Viewer, Outsider, Admin })
                Db.Add(new UserEntity { Id = user, Email = $"{user:N}@example.test", FirstName = "Test", LastName = user.ToString()[..4] });
            Db.SaveChanges();
            // Phase 15: what the old "Estimates" workspace gave (Owner, Editor, Viewer roles on its packs) is now a share
            // on each new pack of the tenant; the creator owns the pack and Outsider gets nothing.
            Db.SavingChanges += (_, _) =>
            {
                foreach (var pack in Db.ChangeTracker.Entries<OntologyPackEntity>()
                    .Where(entry => entry.State == EntityState.Added && entry.Entity.TenantId == TenantId).Select(entry => entry.Entity).ToArray())
                    foreach (var (user, role) in new[] { (Owner, OntologyRole.Owner), (Editor, OntologyRole.Editor), (Viewer, OntologyRole.Viewer) })
                        if (user != pack.CreatedByUserId)
                            Db.Add(new OntologyPackShareEntity
                            {
                                TenantId = TenantId,
                                PackId = pack.Id,
                                UserId = user,
                                Permissions = OntologyAccessPolicy.FromRole(role),
                                SharedByUserId = pack.CreatedByUserId
                            });
            };
        }

        public OntologyPackQueryService Queries(Guid user, params string[] permissions) =>
            new(new OntologyPackRepository(Db), OntologyTestServices.Access(Db, user, permissions), new FunctionCatalog());

        // Owner, Editor and Admin may create ontologies (as the workspace roles allowed before Phase 15).
        public OntologyPackCommandService Commands(Guid user, params string[] permissions) =>
            new(new OntologyPackRepository(Db), OntologyTestServices.Access(Db, user,
                    user == Owner || user == Editor || user == Admin ? [.. permissions, Permissions.Ontology.Create] : permissions),
                new FunctionCatalog(),
                new RecordingAudit(Audit), NullLogger<OntologyPackCommandService>.Instance, new OntologyTestServices.NoSourceIndexer());

        public async Task<Guid> PublishExampleAsync()
        {
            // The Owner creates it, so Editor and Viewer keep the roles the old workspace gave them (through shares).
            var imported = (await Commands(Owner).ImportAsync(TenantId, Owner, new(OntologyLanguageTests.ExampleFile()), default)).Value!;
            Assert.True((await Commands(Owner).PublishAsync(TenantId, Owner, imported.PackId, imported.VersionId, default)).IsSuccess);
            return imported.PackId;
        }

        public void Dispose() => Db.Dispose();
    }

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, OntologyJson.Options);

    internal static JsonElement Body<T>(T value) =>
        JsonSerializer.SerializeToElement(value, OntologyJson.Options);

    // The registered function implementations, as the production registry lists them.
    internal sealed class FunctionCatalog : IOntologyFunctionRegistry
    {
        public IReadOnlyList<OntologyFunctionDescriptor> Catalog =>
        [
            new("files.analyze", "File analysis", "Run Python.", OntologyFunctionKind.ProviderHosted),
            new("knowledge.search", "Knowledge search", "Search.", OntologyFunctionKind.AppExecuted)
        ];

        public Task<IReadOnlyList<OntologyFunctionDescriptor>> CatalogForTenantAsync(Guid tenantId,
            CancellationToken cancellationToken) => Task.FromResult(Catalog);

        public Task<IReadOnlyList<OntologyFunctionTool>> GetAvailableToolsAsync(
            OntologyFunctionContext context, IReadOnlyCollection<string> selectedApiNames, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public OntologyFunctionCallDescription Describe(string toolName, string argumentsJson) => throw new NotSupportedException();

        public Task<OntologyFunctionInvocation> InvokeAsync(
            OntologyFunctionContext context, string toolName, string argumentsJson, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingAudit(List<AuditLogEntry> entries) : IAuditLogWriter
    {
        public Task WriteAsync(AuditLogEntry entry, CancellationToken cancellationToken)
        {
            entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> invoke) where T : class
    {
        var proxy = DispatchProxy.Create<T, StubProxy>();
        ((StubProxy)(object)proxy).Handler = invoke;
        return proxy;
    }

    public class StubProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }
}
