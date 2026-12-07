using Lumora.Core.Infrastructure.Persistence;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Ontology.Actions;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Features.Ontology.Services;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class OntologyActionTests
{
    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 11, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RecordingAudit : IAuditLogWriter
    {
        public List<AuditLogEntry> Entries { get; } = [];

        public Task WriteAsync(AuditLogEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class Setup : IDisposable
    {
        public OntologyEngineTests.DataFixture Data { get; private init; } = null!;
        public ManualClock Clock { get; } = new();
        public RecordingAudit Audit { get; } = new();

        public static async Task<Setup> CreateAsync() => new() { Data = await OntologyEngineTests.DataFixture.IndexedAsync() };

        public OntologyActionService Actions(Guid user, params string[] permissions) => new(
            new OntologyPackRepository(Data.Db), new OntologyActionRepository(Data.Db), Data.Objects(user, permissions),
            OntologyTestServices.Access(Data.Db, user, permissions), [], new UnitOfWork(Data.Db), Audit,
            OntologyTestServices.Notifier(Data.Db), NullLogger<OntologyActionService>.Instance, Clock);

        public async Task<JsonElement> PropertiesAsync(string type, string key)
        {
            Data.Db.ChangeTracker.Clear();
            var item = await Data.Db.OntologyObject.AsNoTracking().SingleAsync(row => row.PackId == Data.PackId && row.ObjectType == type && row.PrimaryKey == key);
            return item.Properties.RootElement.Clone();
        }

        public async Task<string?> StatusAsync(string key) => (await PropertiesAsync("estimateProject", key)).GetProperty("status").GetString();

        public void Dispose() => Data.Dispose();
    }

    private static ApplyActionRequest Parameters(object value) => new(JsonSerializer.SerializeToElement(value));

    [Fact]
    public async Task An_editor_submits_a_draft_and_the_log_keeps_before_and_after()
    {
        using var setup = await Setup.CreateAsync();

        var result = await setup.Actions(setup.Data.Editor).ApplyAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId,
            "submitEstimate", Parameters(new { project = "P-301" }), default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(OntologyActionOutcome.Applied, result.Value!.Outcome);
        Assert.Equal("Submit estimate: P-301 · School gym", result.Value.Summary);
        var properties = await setup.PropertiesAsync("estimateProject", "P-301");
        Assert.Equal("Submitted", properties.GetProperty("status").GetString());
        Assert.Equal("2026-11-11", properties.GetProperty("submittedOn").GetString());
        var edit = Assert.Single(result.Value.Edits);
        Assert.Equal(OntologyObjectEditOperation.Modified, edit.Operation);
        Assert.Equal("Draft", edit.Before!.Value.GetProperty("status").GetString());
        Assert.Equal("Submitted", edit.After!.Value.GetProperty("status").GetString());
        Assert.Equal(2, (await setup.Data.Db.OntologyObject.AsNoTracking().SingleAsync(row => row.PrimaryKey == "P-301")).Version);
        var log = await setup.Data.Db.OntologyActionLogEntry.AsNoTracking().SingleAsync();
        Assert.Equal(setup.Data.Editor, log.RequestedByUserId);
        Assert.Contains(setup.Audit.Entries, entry => entry.Action == "OntologyActionApplied");
    }

    [Fact]
    public async Task Submission_criteria_and_parameters_are_checked_before_anything_changes()
    {
        using var setup = await Setup.CreateAsync();
        var actions = setup.Actions(setup.Data.Editor);

        var won = await actions.ApplyAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId, "submitEstimate", Parameters(new { project = "P-101" }), default);
        var missing = await actions.ApplyAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId, "submitEstimate", Parameters(new { }), default);
        var unknown = await actions.ApplyAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId, "submitEstimate", Parameters(new { project = "P-404" }), default);
        var extra = await actions.ApplyAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId, "submitEstimate",
            Parameters(new { project = "P-301", note = "x" }), default);

        Assert.Equal("Only draft estimates can be submitted.", won.Error!.Message);
        Assert.Contains("is required", missing.Error!.Message);
        Assert.Contains("No Estimate project 'P-404'", unknown.Error!.Message);
        Assert.Contains("Unknown parameter 'note'", extra.Error!.Message);
        Assert.Equal("Won", await setup.StatusAsync("P-101"));
        Assert.Empty(setup.Data.Db.OntologyActionLogEntry);
    }

    [Fact]
    public async Task Viewers_cannot_run_editor_actions_and_outsiders_see_nothing()
    {
        using var setup = await Setup.CreateAsync();

        var viewer = await setup.Actions(setup.Data.Viewer).ApplyAsync(setup.Data.TenantId, setup.Data.Viewer, setup.Data.PackId,
            "submitEstimate", Parameters(new { project = "P-301" }), default);
        var outsider = await setup.Actions(setup.Data.Outsider).ApplyAsync(setup.Data.TenantId, setup.Data.Outsider, setup.Data.PackId,
            "submitEstimate", Parameters(new { project = "P-301" }), default);
        var listed = await setup.Actions(setup.Data.Viewer).ListActionTypesAsync(setup.Data.TenantId, setup.Data.Viewer, setup.Data.PackId,
            "estimateProject", default);

        Assert.Equal(OntologyActionErrors.EditorRequired, viewer.Error);
        Assert.Equal(OntologyErrors.PackNotFound, outsider.Error);
        Assert.Equal("Draft", await setup.StatusAsync("P-301"));
        Assert.Equal(["addNote", "markWon", "submitEstimate"], listed.Value!.Actions.Select(action => action.ApiName));
        Assert.All(listed.Value.Actions, action => Assert.False(action.CanApply));
        Assert.True(listed.Value.Actions.Single(action => action.ApiName == "markWon").CanRequest);
        var project = Assert.Single(listed.Value.Actions.Single(action => action.ApiName == "submitEstimate").Parameters);
        Assert.Equal(("project", "estimateProject", true), (project.ApiName, project.ObjectType, project.IsRequired));
    }

    [Fact]
    public async Task Edits_to_file_rows_survive_reindexing_and_revert_restores_the_file_value()
    {
        using var setup = await Setup.CreateAsync();
        var actions = setup.Actions(setup.Data.Editor);
        var applied = await actions.ApplyAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId, "submitEstimate", Parameters(new { project = "P-301" }), default);

        var reupload = await setup.Data.Sources(setup.Data.Editor).UploadAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId,
            EstimatesWorkbook.FileName, EstimatesWorkbook.Create(), default);
        Assert.True(reupload.IsSuccess, reupload.Error?.Message);
        Assert.Equal("Submitted", await setup.StatusAsync("P-301"));

        setup.Data.Db.ChangeTracker.Clear();
        var reverted = await setup.Actions(setup.Data.Editor).RevertAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId,
            applied.Value!.LogEntryId!.Value, default);
        Assert.True(reverted.IsSuccess, reverted.Error?.Message);
        Assert.Equal("Draft", await setup.StatusAsync("P-301"));
        Assert.Empty(setup.Data.Db.OntologyObjectEdit);
        var again = await setup.Actions(setup.Data.Editor).RevertAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId,
            applied.Value.LogEntryId!.Value, default);
        Assert.Equal(OntologyActionErrors.AlreadyReverted, again.Error);

        setup.Data.Db.ChangeTracker.Clear();
        var log = await setup.Actions(setup.Data.Viewer).ListLogAsync(setup.Data.TenantId, setup.Data.Viewer, setup.Data.PackId, null, default);
        Assert.Equal([OntologyActionLogKind.Revert, OntologyActionLogKind.Apply], log.Value!.Entries.Select(entry => entry.Kind));
        Assert.True(log.Value.Entries[1].Reverted);
        Assert.All(log.Value.Entries, entry => Assert.False(entry.CanRevert));
    }

    [Fact]
    public async Task The_action_log_shows_each_caller_only_the_edits_and_properties_its_policy_allows()
    {
        using var setup = await Setup.CreateAsync();
        var data = setup.Data;
        // P-101 (Tokyo) is made a draft again so both a visible and a hidden project can be submitted.
        var tokyo = await data.Db.OntologyObject.SingleAsync(item => item.PrimaryKey == "P-101");
        var properties = JsonNode.Parse(tokyo.Properties.RootElement.GetRawText())!.AsObject();
        properties["status"] = "Draft";
        tokyo.Properties = JsonDocument.Parse(properties.ToJsonString());
        await data.Db.SaveChangesAsync();
        foreach (var project in new[] { "P-101", "P-301" })
        {
            var applied = await setup.Actions(data.Editor).ApplyAsync(data.TenantId, data.Editor, data.PackId, "submitEstimate",
                Parameters(new { project }), default);
            Assert.True(applied.IsSuccess, applied.Error?.Message);
        }
        // Then the Owner publishes a policy: Tokyo only for everyone but Owners; submission dates for Owners.
        var commands = data.Commands(data.Owner);
        var draft = (await commands.CreateDraftAsync(data.TenantId, data.Owner, data.PackId, default)).Value!;
        var type = OntologyLanguageTests.ExampleModel().ObjectTypes.Single(item => item.ApiName == "estimateProject") with
        {
            Security = new([new("officeCode", OntologyFilterOperator.Equals, JsonSerializer.SerializeToElement("TK1"))], [OntologyRole.Owner],
                [new(["submittedOn"], [OntologyRole.Owner])])
        };
        Assert.True((await commands.UpsertDefinitionAsync(data.TenantId, data.Owner, data.PackId, draft.Id, OntologyDefinitionKind.ObjectType,
            "estimateProject", JsonSerializer.SerializeToElement(type, OntologyJson.Options), default)).IsSuccess);
        Assert.True((await commands.PublishAsync(data.TenantId, data.Owner, data.PackId, draft.Id, default)).IsSuccess);
        data.Db.ChangeTracker.Clear();

        async Task<IReadOnlyList<ObjectEditResponse>> EditsFor(Guid user) =>
            (await setup.Actions(user).ListLogAsync(data.TenantId, user, data.PackId, null, default)).Value!.Entries.SelectMany(entry => entry.Edits).ToArray();

        var viewer = await EditsFor(data.Viewer);
        var edit = Assert.Single(viewer);
        Assert.Equal("P-101", edit.PrimaryKey);
        Assert.False(edit.After!.Value.TryGetProperty("submittedOn", out _));
        Assert.False(edit.Before!.Value.TryGetProperty("submittedOn", out _));
        Assert.Equal("Submitted", edit.After.Value.GetProperty("status").GetString());
        var owner = await EditsFor(data.Owner);
        Assert.Equal(["P-101", "P-301"], owner.Select(item => item.PrimaryKey).Order());
        Assert.All(owner, item => Assert.True(item.After!.Value.TryGetProperty("submittedOn", out _)));
    }

    [Fact]
    public async Task An_edit_whose_row_left_the_file_is_kept_and_reported()
    {
        using var setup = await Setup.CreateAsync();
        await setup.Actions(setup.Data.Editor).ApplyAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId,
            "submitEstimate", Parameters(new { project = "P-301" }), default);
        var withoutGym = EstimatesWorkbook.Create(("Offices", EstimatesWorkbook.Offices),
            ("Projects", EstimatesWorkbook.Projects.Where(row => row[0] != "P-301").ToArray()), ("Lines", EstimatesWorkbook.Lines));

        var reupload = await setup.Data.Sources(setup.Data.Editor).UploadAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId,
            EstimatesWorkbook.FileName, withoutGym, default);

        Assert.Contains(reupload.Value!.Errors, error => error.Message.Contains("P-301", StringComparison.Ordinal) && error.Message.Contains("edit is kept", StringComparison.Ordinal));
        Assert.True((await setup.Data.Db.OntologyObjectEdit.AsNoTracking().SingleAsync()).Orphaned);
        var restored = await setup.Data.Sources(setup.Data.Editor).UploadAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId,
            EstimatesWorkbook.FileName, EstimatesWorkbook.Create(), default);
        Assert.True(restored.IsSuccess);
        Assert.Equal("Submitted", await setup.StatusAsync("P-301"));
        Assert.False((await setup.Data.Db.OntologyObjectEdit.AsNoTracking().SingleAsync()).Orphaned);
    }

    [Fact]
    public async Task Revert_refuses_when_a_later_action_changed_the_object()
    {
        using var setup = await Setup.CreateAsync();
        var submitted = await setup.Actions(setup.Data.Editor).ApplyAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId,
            "submitEstimate", Parameters(new { project = "P-301" }), default);
        var request = await setup.Actions(setup.Data.Editor).ApplyAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId,
            "markWon", Parameters(new { project = "P-301" }), default);
        Assert.True((await setup.Actions(setup.Data.Owner).ConfirmAsync(setup.Data.TenantId, setup.Data.Owner, request.Value!.Proposal!.Id, default)).IsSuccess);

        setup.Data.Db.ChangeTracker.Clear();
        var reverted = await setup.Actions(setup.Data.Editor).RevertAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId,
            submitted.Value!.LogEntryId!.Value, default);

        Assert.Equal(OntologyActionErrors.ChangedSince, reverted.Error);
        Assert.Equal("Won", await setup.StatusAsync("P-301"));
    }

    [Fact]
    public async Task An_approval_action_waits_for_an_owner_who_is_not_the_requester()
    {
        using var setup = await Setup.CreateAsync();
        // P-104 is Submitted in the workbook.
        var request = await setup.Actions(setup.Data.Viewer).ApplyAsync(setup.Data.TenantId, setup.Data.Viewer, setup.Data.PackId,
            "markWon", Parameters(new { project = "P-104" }), default);
        Assert.True(request.IsSuccess, request.Error?.Message);
        Assert.Equal(OntologyActionOutcome.Pending, request.Value!.Outcome);
        var proposal = request.Value.Proposal!;
        Assert.Equal(OntologyActionProposalStatus.Pending, proposal.Status);
        Assert.False(proposal.CanConfirm);
        Assert.True(proposal.CanReject);
        Assert.Equal("Submitted", await setup.StatusAsync("P-104"));
        // The owners (never the requester) are told a request waits for them, with a link to the Actions tab.
        var requested = await setup.Data.Db.Notification.AsNoTracking().Where(item => item.Type == NotificationType.Approval).ToListAsync();
        Assert.Contains(requested, item => item.UserId == setup.Data.Owner);
        Assert.DoesNotContain(requested, item => item.UserId == setup.Data.Viewer || item.UserId == setup.Data.Editor);
        var ownerNotice = requested.First(item => item.UserId == setup.Data.Owner);
        Assert.Equal($"/ontology/packs/{setup.Data.PackId}?tab=actions",
            Lumora.Core.Application.Features.Notifications.Services.NotificationMetadata.Link(ownerNotice.Metadata));
        var data = Lumora.Core.Application.Features.Notifications.Services.NotificationMetadata.Data(ownerNotice.Metadata)!;
        Assert.Equal((OntologyActionNotifier.Keys.Requested, "Mark estimate as won: P-104 · Station roof"),
            (data[OntologyActionNotifier.Keys.Kind], data[OntologyActionNotifier.Keys.Summary]));

        Assert.Equal(OntologyActionErrors.OwnerRequired,
            (await setup.Actions(setup.Data.Viewer).ConfirmAsync(setup.Data.TenantId, setup.Data.Viewer, proposal.Id, default)).Error);
        Assert.Equal(OntologyActionErrors.OwnerRequired,
            (await setup.Actions(setup.Data.Editor).ConfirmAsync(setup.Data.TenantId, setup.Data.Editor, proposal.Id, default)).Error);
        var pending = await setup.Actions(setup.Data.Owner).ListProposalsAsync(setup.Data.TenantId, setup.Data.Owner, setup.Data.PackId,
            OntologyActionProposalStatus.Pending, default);
        Assert.True(Assert.Single(pending.Value!).CanConfirm);

        var approved = await setup.Actions(setup.Data.Owner).ConfirmAsync(setup.Data.TenantId, setup.Data.Owner, proposal.Id, default);

        Assert.True(approved.IsSuccess, approved.Error?.Message);
        Assert.Equal("Won", await setup.StatusAsync("P-104"));
        var log = await setup.Data.Db.OntologyActionLogEntry.AsNoTracking().SingleAsync();
        Assert.Equal((setup.Data.Viewer, setup.Data.Owner, proposal.Id), (log.RequestedByUserId, log.ApprovedByUserId!.Value, log.ProposalId!.Value));
        Assert.Equal(OntologyActionProposalStatus.Applied, (await setup.Data.Db.OntologyActionProposal.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(OntologyActionErrors.NotPending,
            (await setup.Actions(setup.Data.Owner).ConfirmAsync(setup.Data.TenantId, setup.Data.Owner, proposal.Id, default)).Error);
        Assert.Contains(setup.Audit.Entries, entry => entry.Action == "OntologyActionApproved");
        // The requester is told the outcome.
        var decided = await setup.Data.Db.Notification.AsNoTracking().SingleAsync(item => item.UserId == setup.Data.Viewer);
        Assert.Equal(OntologyActionNotifier.Keys.Approved,
            Lumora.Core.Application.Features.Notifications.Services.NotificationMetadata.Data(decided.Metadata)![OntologyActionNotifier.Keys.Kind]);
    }

    [Fact]
    public async Task Notes_are_native_objects_created_by_an_action_and_linked_by_their_foreign_key()
    {
        using var setup = await Setup.CreateAsync();

        var added = await setup.Actions(setup.Data.Editor).ApplyAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId,
            "addNote", Parameters(new { project = "P-101", text = "Check the coating quantity" }), default);

        Assert.True(added.IsSuccess, added.Error?.Message);
        var created = Assert.Single(added.Value!.Edits);
        Assert.Equal((OntologyObjectEditOperation.Created, "estimateNote"), (created.Operation, created.ObjectType));
        var notes = await setup.Data.Objects(setup.Data.Viewer).QueryAsync(setup.Data.TenantId, setup.Data.Viewer, setup.Data.PackId,
            new("estimateProject", Traverse: new("P-101", "notes")), default);
        var note = Assert.Single(notes.Value!.Objects);
        Assert.Equal("Check the coating quantity", note.Title);
        Assert.Null((await setup.Data.Db.OntologyObject.AsNoTracking().SingleAsync(row => row.ObjectType == "estimateNote")).SourceFileId);

        setup.Data.Db.ChangeTracker.Clear();
        var reverted = await setup.Actions(setup.Data.Editor).RevertAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId,
            added.Value.LogEntryId!.Value, default);
        Assert.True(reverted.IsSuccess, reverted.Error?.Message);
        Assert.False(await setup.Data.Db.OntologyObject.AnyAsync(row => row.ObjectType == "estimateNote"));
    }

    [Fact]
    public async Task Agent_proposals_change_nothing_until_the_user_confirms_and_then_expire()
    {
        using var setup = await Setup.CreateAsync();
        var scope = await setup.Data.ScopeAsync();
        var origin = new ActionProposalOrigin(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var parameters = JsonSerializer.SerializeToElement(new { project = "P-301" });

        var proposed = await setup.Actions(setup.Data.Editor).ProposeAsync(scope, setup.Data.Editor, origin, "submitEstimate", parameters, default);

        Assert.True(proposed.IsSuccess, proposed.Error?.Message);
        Assert.Equal("Draft", await setup.StatusAsync("P-301"));
        Assert.True(proposed.Value!.CanConfirm);
        Assert.Equal(origin.RunId, proposed.Value.RunId);
        // Someone else cannot see or decide an agent proposal made for this user.
        Assert.Equal(OntologyActionErrors.ProposalNotFound,
            (await setup.Actions(setup.Data.Owner).ConfirmAsync(setup.Data.TenantId, setup.Data.Owner, proposed.Value.Id, default)).Error);
        var forRuns = await setup.Actions(setup.Data.Editor).ListForRunsAsync(setup.Data.TenantId, setup.Data.Editor, [origin.RunId!.Value], default);
        Assert.Equal(proposed.Value.Id, Assert.Single(forRuns).Id);

        var confirmed = await setup.Actions(setup.Data.Editor).ConfirmAsync(setup.Data.TenantId, setup.Data.Editor, proposed.Value.Id, default);
        Assert.True(confirmed.IsSuccess, confirmed.Error?.Message);
        Assert.Equal("Submitted", await setup.StatusAsync("P-301"));
        Assert.Equal(origin.AgentId, (await setup.Data.Db.OntologyActionLogEntry.AsNoTracking().SingleAsync()).AgentId);

        var late = await setup.Actions(setup.Data.Editor).ProposeAsync(scope, setup.Data.Editor, origin, "addNote",
            JsonSerializer.SerializeToElement(new { project = "P-301", text = "Follow up" }), default);
        setup.Clock.Now += OntologyActionService.ProposalLifetime + TimeSpan.FromMinutes(1);
        Assert.Equal(OntologyActionProposalStatus.Expired,
            (await setup.Actions(setup.Data.Editor).GetProposalAsync(setup.Data.TenantId, setup.Data.Editor, late.Value!.Id, default)).Value!.Status);
        Assert.Equal(OntologyActionErrors.Expired,
            (await setup.Actions(setup.Data.Editor).ConfirmAsync(setup.Data.TenantId, setup.Data.Editor, late.Value.Id, default)).Error);
    }

    [Fact]
    public async Task The_sweep_expires_pending_proposals_and_a_failed_reply_cancels_its_own()
    {
        using var setup = await Setup.CreateAsync();
        var scope = await setup.Data.ScopeAsync();
        var origin = new ActionProposalOrigin(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var actions = setup.Actions(setup.Data.Editor);
        async Task<Guid> ProposeAsync(string text) => (await actions.ProposeAsync(scope, setup.Data.Editor, origin, "addNote",
            JsonSerializer.SerializeToElement(new { project = "P-301", text }), default)).Value!.Id;
        async Task<OntologyActionProposalStatus> StatusOf(Guid id)
        {
            setup.Data.Db.ChangeTracker.Clear();
            return (await setup.Data.Db.OntologyActionProposal.AsNoTracking().SingleAsync(item => item.Id == id)).Status;
        }

        var failedReply = await ProposeAsync("Never shown");
        var decided = await ProposeAsync("Confirmed");
        Assert.True((await actions.ConfirmAsync(setup.Data.TenantId, setup.Data.Editor, decided, default)).IsSuccess);
        await actions.CancelProposalsOfFailedReplyAsync(setup.Data.TenantId, [failedReply, decided], default);
        Assert.Equal(OntologyActionProposalStatus.Cancelled, await StatusOf(failedReply));
        Assert.Equal(OntologyActionProposalStatus.Applied, await StatusOf(decided));

        var waiting = await ProposeAsync("Left waiting");
        Assert.Equal(0, await actions.ExpirePendingAsync(100, default));
        setup.Clock.Now += OntologyActionService.ProposalLifetime + TimeSpan.FromMinutes(1);
        Assert.Equal(1, await actions.ExpirePendingAsync(100, default));
        Assert.Equal(OntologyActionProposalStatus.Expired, await StatusOf(waiting));
        Assert.Equal(0, await actions.ExpirePendingAsync(100, default));
    }

    [Fact]
    public async Task A_viewer_cannot_confirm_a_proposal_and_a_stale_proposal_fails_with_the_reason()
    {
        using var setup = await Setup.CreateAsync();
        var scope = await setup.Data.ScopeAsync();
        var origin = new ActionProposalOrigin(Guid.NewGuid(), null, null);
        var forViewer = await setup.Actions(setup.Data.Viewer).ProposeAsync(scope, setup.Data.Viewer, origin, "submitEstimate",
            JsonSerializer.SerializeToElement(new { project = "P-301" }), default);
        Assert.False(forViewer.Value!.CanConfirm);
        Assert.Equal(OntologyActionErrors.EditorRequired,
            (await setup.Actions(setup.Data.Viewer).ConfirmAsync(setup.Data.TenantId, setup.Data.Viewer, forViewer.Value.Id, default)).Error);
        var rejected = await setup.Actions(setup.Data.Viewer).RejectAsync(setup.Data.TenantId, setup.Data.Viewer, forViewer.Value.Id, default);
        Assert.Equal(OntologyActionProposalStatus.Rejected, rejected.Value!.Status);

        var stale = await setup.Actions(setup.Data.Editor).ProposeAsync(scope, setup.Data.Editor, origin, "submitEstimate",
            JsonSerializer.SerializeToElement(new { project = "P-301" }), default);
        await setup.Actions(setup.Data.Editor).ApplyAsync(setup.Data.TenantId, setup.Data.Editor, setup.Data.PackId, "submitEstimate",
            Parameters(new { project = "P-301" }), default);
        setup.Data.Db.ChangeTracker.Clear();
        var confirmed = await setup.Actions(setup.Data.Editor).ConfirmAsync(setup.Data.TenantId, setup.Data.Editor, stale.Value!.Id, default);

        Assert.Equal("Only draft estimates can be submitted.", confirmed.Error!.Message);
        var stored = await setup.Data.Db.OntologyActionProposal.AsNoTracking().SingleAsync(item => item.Id == stale.Value.Id);
        Assert.Equal((OntologyActionProposalStatus.Failed, "Only draft estimates can be submitted."), (stored.Status, stored.FailureMessage));
    }

    [Fact]
    public async Task An_owner_approves_a_rename_of_the_requesters_own_thread_read_as_the_requester_sees_it()
    {
        using var fixture = new OntologyServiceTests.Fixture();
        var imported = await fixture.Commands(fixture.Editor).ImportAsync(fixture.TenantId, fixture.Editor,
            new(OntologyLanguageTests.ExampleFile("workspace-activity.ontology.json")), default);
        Assert.True(imported.IsSuccess, imported.Error?.Message);
        var published = await fixture.Commands(fixture.Owner).PublishAsync(fixture.TenantId, fixture.Owner,
            imported.Value!.PackId, imported.Value.VersionId, default);
        Assert.True(published.IsSuccess, published.Error?.Message);
        var packId = imported.Value.PackId;
        // A thread of the viewer: only its owner sees it through the threads source.
        var thread = new AgentChatSessionEntity { TenantId = fixture.TenantId, UserId = fixture.Viewer, AgentId = Guid.NewGuid(), Title = "Old title" };
        fixture.Db.Add(thread);
        await fixture.Db.SaveChangesAsync();
        var sessions = new RecordingSessions();
        OntologyActionService Actions(Guid user) => new(new OntologyPackRepository(fixture.Db), new OntologyActionRepository(fixture.Db),
            new OntologyObjectService(new OntologyPackRepository(fixture.Db), new OntologyObjectRepository(fixture.Db),
                OntologyTestServices.Access(fixture.Db, user), [new ThreadsSystemSource(fixture.Db)],
                OntologyTestServices.Callers(fixture.Db, OntologyTestServices.Access(fixture.Db, user))),
            OntologyTestServices.Access(fixture.Db, user), [new ThreadsSystemWriter(fixture.Db, sessions)],
            new UnitOfWork(fixture.Db), new RecordingAudit(), OntologyTestServices.Notifier(fixture.Db), NullLogger<OntologyActionService>.Instance);

        var requested = await Actions(fixture.Viewer).ApplyAsync(fixture.TenantId, fixture.Viewer, packId, "renameThread",
            Parameters(new { thread = thread.Id.ToString(), title = "Q3 review" }), default);
        Assert.True(requested.IsSuccess, requested.Error?.Message);
        Assert.Equal(OntologyActionOutcome.Pending, requested.Value!.Outcome);
        Assert.Empty(sessions.Updates);

        fixture.Db.ChangeTracker.Clear();
        var approved = await Actions(fixture.Owner).ConfirmAsync(fixture.TenantId, fixture.Owner, requested.Value.Proposal!.Id, default);

        Assert.True(approved.IsSuccess, approved.Error?.Message);
        var update = Assert.Single(sessions.Updates);
        Assert.Equal(("Q3 review", thread.AgentId, thread.Id), (update.Request.Title, update.AgentId, update.SessionId));
        var log = await fixture.Db.OntologyActionLogEntry.AsNoTracking().SingleAsync();
        Assert.Equal((fixture.Viewer, (Guid?)fixture.Owner), (log.RequestedByUserId, log.ApprovedByUserId));
    }

    [Fact]
    public async Task Purging_an_archived_pack_removes_its_data_and_keeps_the_action_log()
    {
        using var setup = await Setup.CreateAsync();
        var data = setup.Data;
        Assert.True((await setup.Actions(data.Editor).ApplyAsync(data.TenantId, data.Editor, data.PackId, "submitEstimate",
            Parameters(new { project = "P-301" }), default)).IsSuccess);
        Assert.True((await setup.Actions(data.Editor).ApplyAsync(data.TenantId, data.Editor, data.PackId, "addNote",
            Parameters(new { project = "P-301", text = "Check rebar" }), default)).IsSuccess);
        Assert.True((await setup.Actions(data.Viewer).ApplyAsync(data.TenantId, data.Viewer, data.PackId, "markWon",
            Parameters(new { project = "P-104" }), default)).IsSuccess);
        var source = await data.Db.OntologySourceFile.AsNoTracking().SingleAsync();
        var blob = (await data.Db.File.AsNoTracking().SingleAsync(item => item.Id == source.FileId)).BlobName;
        var agent = OntologyTestServices.Use(new AgentEntity { TenantId = data.TenantId, Name = "Uses the pack", Status = AgentStatus.Ready }, data.PackId);
        data.Db.Add(agent);
        await data.Db.SaveChangesAsync();
        OntologyPackPurgeService Purge(Guid user) => new(new OntologyPackRepository(data.Db), OntologyTestServices.Access(data.Db, user),
            new OntologySourceFileRepository(data.Db), new OntologyObjectRepository(data.Db), new OntologyActionRepository(data.Db),
            new AgentRepository(data.Db), TestFiles.Service(data.Db, data.Storage), setup.Audit,
            NullLogger<OntologyPackPurgeService>.Instance);

        Assert.Equal(OntologyErrors.PackNotArchived, (await Purge(data.Owner).PurgeDataAsync(data.TenantId, data.Owner, data.PackId, default)).Error);
        Assert.True((await data.Commands(data.Owner).ArchiveAsync(data.TenantId, data.Owner, data.PackId, default)).IsSuccess);
        Assert.Contains("1 agent(s) still use this pack", (await Purge(data.Owner).PurgeDataAsync(data.TenantId, data.Owner, data.PackId, default)).Error!.Message);
        data.Db.Remove(await data.Db.Agent.SingleAsync(item => item.Id == agent.Id));
        await data.Db.SaveChangesAsync();
        // Purging needs ONTO_DELETE: a Viewer is refused.
        Assert.False((await Purge(data.Viewer).PurgeDataAsync(data.TenantId, data.Viewer, data.PackId, default)).IsSuccess);
        var logBefore = await data.Db.OntologyActionLogEntry.CountAsync();

        var purged = await Purge(data.Owner).PurgeDataAsync(data.TenantId, data.Owner, data.PackId, default);

        Assert.True(purged.IsSuccess, purged.Error?.Message);
        Assert.Equal(1, purged.Value!.SourceFiles);
        Assert.True(purged.Value.Objects > 10);
        Assert.Equal(1, purged.Value.Edits);
        Assert.Equal(1, purged.Value.Proposals);
        data.Db.ChangeTracker.Clear();
        Assert.False(await data.Db.OntologyObject.AnyAsync(item => item.PackId == data.PackId));
        Assert.False(await data.Db.OntologySourceFile.AnyAsync(item => item.PackId == data.PackId));
        Assert.False(await data.Db.OntologyObjectEdit.AnyAsync(item => item.PackId == data.PackId));
        Assert.False(await data.Db.OntologyActionProposal.AnyAsync(item => item.PackId == data.PackId));
        Assert.Equal(logBefore, await data.Db.OntologyActionLogEntry.CountAsync());
        Assert.Equal(FileStatus.Deleted, (await data.Db.File.AsNoTracking().SingleAsync(item => item.Id == source.FileId)).Status);
        Assert.DoesNotContain(blob, data.Storage.Blobs.Keys);
        Assert.Contains(setup.Audit.Entries, entry => entry.Action == "OntologyPackDataPurged");
    }

    [Fact]
    public void Native_keys_are_short_readable_and_distinct()
    {
        var keys = Enumerable.Range(0, 2000).Select(_ => OntologyActionPlanner.NewNativeKey()).ToList();
        Assert.All(keys, key => Assert.Matches("^[0-9A-HJKMNP-TV-Z]{5}-[0-9A-HJKMNP-TV-Z]{5}$", key));
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void An_object_parameter_given_as_an_object_uses_its_primary_key()
    {
        var model = OntologyLanguageTests.ExampleModel();
        var submit = model.ActionTypes.Single(action => action.ApiName == "submitEstimate");

        var asObject = OntologyActionPlanner.ReadParameters(model, submit,
            JsonSerializer.SerializeToElement(new { project = new { projectCode = "P-301", name = "School gym" } }));
        var withoutKey = OntologyActionPlanner.ReadParameters(model, submit,
            JsonSerializer.SerializeToElement(new { project = new { name = "School gym" } }));

        Assert.True(asObject.IsSuccess, asObject.Error?.Message);
        Assert.Equal("P-301", asObject.Value.ObjectKeys["project"]);
        Assert.Equal("P-301", asObject.Value.Normalized["project"]!.GetValue<string>());
        Assert.Contains("takes the estimateProject key (its projectCode) as a string", withoutKey.Error!.Message);
    }

    [Fact]
    public async Task The_threads_writer_renames_only_the_callers_thread_through_the_session_service()
    {
        var db = InMemoryAppDb.Create();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var session = new AgentChatSessionEntity { TenantId = tenantId, UserId = userId, AgentId = Guid.NewGuid(), Title = "Old title" };
        db.Add(session);
        await db.SaveChangesAsync();
        var sessions = new RecordingSessions();
        var writer = new ThreadsSystemWriter(db, sessions);

        var renamed = await writer.ModifyAsync(tenantId, userId, session.Id.ToString(), new Dictionary<string, JsonNode?> { ["title"] = "New title" }, null, default);
        var stranger = await writer.ModifyAsync(tenantId, Guid.NewGuid(), session.Id.ToString(), new Dictionary<string, JsonNode?> { ["title"] = "x" }, null, default);
        var otherField = await writer.ModifyAsync(tenantId, userId, session.Id.ToString(), new Dictionary<string, JsonNode?> { ["agentId"] = "x" }, null, default);
        var stale = await writer.ModifyAsync(tenantId, userId, session.Id.ToString(), new Dictionary<string, JsonNode?> { ["title"] = "Back" },
            new Dictionary<string, JsonNode?> { ["title"] = "Something else" }, default);

        Assert.Equal("Old title", renamed.Value!["title"]!.GetValue<string>());
        Assert.Equal(("New title", session.AgentId, session.Id), (sessions.Updates.Single().Request.Title, sessions.Updates.Single().AgentId, sessions.Updates.Single().SessionId));
        Assert.False(stranger.IsSuccess);
        Assert.False(otherField.IsSuccess);
        Assert.Equal(OntologyActionErrors.ChangedSince, stale.Error);
    }

    private sealed class RecordingSessions : IAgentChatSessionService
    {
        public List<(Guid AgentId, Guid SessionId, UpdateChatSessionRequest Request)> Updates { get; } = [];

        public Task<Result<AgentChatSessionResponse>> UpdateAsync(Guid tenantId, Guid userId, Guid agentId, Guid sessionId,
            UpdateChatSessionRequest request, CancellationToken cancellationToken)
        {
            Updates.Add((agentId, sessionId, request));
            return Task.FromResult(Result<AgentChatSessionResponse>.Success(new(sessionId, request.Title, DateTime.UtcNow, DateTime.UtcNow, null, request.Status)));
        }

        public Task<Result<bool>> DeleteAsync(Guid tenantId, Guid userId, Guid agentId, Guid sessionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<int>> DeleteAllAsync(Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
