using Lumora.Core.Infrastructure.Persistence;
using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Evaluations;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Ontology.Actions;
using Lumora.Core.Application.Features.Ontology.Automations;
using Lumora.Core.Application.Features.Ontology.Integrations;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>Phase 9: rule functions, connector paging and OAuth, automation operations, retention, group files, schedules.</summary>
public sealed class Phase9Tests
{
    [Fact]
    public void Multiply_and_stamp_rules_are_checked_against_the_property_type()
    {
        var model = Model();
        Assert.DoesNotContain(OntologyModelValidator.Validate(model, OntologyLanguageTests.Implementations), issue => issue.Severity == OntologyIssueSeverity.Error);
        var stampName = model with
        {
            ActionTypes = model.ActionTypes.Select(action => action.ApiName == "stampSubmitted"
                ? action with { Rules = [action.Rules[0] with { Values = new Dictionary<string, string> { ["property"] = "name" } }] } : action).ToArray()
        };
        Assert.Contains(OntologyModelValidator.Validate(stampName, OntologyLanguageTests.Implementations),
            issue => issue.Path == "actionTypes.stampSubmitted.rules[0].values" && issue.Message.Contains("not a Date or Timestamp"));
    }

    [Fact]
    public async Task Multiply_and_stamp_rules_change_the_stored_object()
    {
        using var data = new OntologyEngineTests.DataFixture();
        var packId = await PublishAsync(data, Model());
        var actions = Actions(data, data.Editor);
        var scaled = await actions.ApplyAsync(data.TenantId, data.Editor, packId, "scaleValue", new(JsonSerializer.SerializeToElement(new { project = "P-101", factor = 1.1 })), default);
        Assert.True(scaled.IsSuccess, scaled.Error?.Message);
        Assert.Equal(594m, (await PropertiesAsync(data, packId, "P-101")).GetProperty("contractValue").GetDecimal());
        var stamped = await actions.ApplyAsync(data.TenantId, data.Editor, packId, "stampSubmitted", new(JsonSerializer.SerializeToElement(new { project = "P-301" })), default);
        Assert.True(stamped.IsSuccess, stamped.Error?.Message);
        Assert.Equal(DateTime.UtcNow.ToString("yyyy-MM-dd"), (await PropertiesAsync(data, packId, "P-301")).GetProperty("submittedOn").GetString());
    }

    [Fact]
    public async Task Connectors_follow_cursor_pages_with_an_oauth_token_and_refuse_links_to_other_hosts()
    {
        using var data = new OntologyEngineTests.DataFixture();
        var model = Phase8Tests.WorkModel();
        model = model with
        {
            Datasources = model.Datasources.Select(binding => binding.ObjectType == "rate" ? binding with { NextField = "next", CursorParameter = "cursor" } : binding).ToArray()
        };
        var packId = await PublishAsync(data, model);
        data.Db.Add(new OntologyOutboundHostEntity { TenantId = data.TenantId, Host = "erp.example.test" });
        data.Db.Add(new OntologyOutboundHostEntity { TenantId = data.TenantId, Host = "login.example.test" });
        data.Db.Add(new OntologyConnectorEntity
        {
            TenantId = data.TenantId,
            Name = "erp",
            BaseUrl = "https://erp.example.test/api",
            CredentialHeader = OntologyIntegrationService.OAuth2,
            CredentialReference = "Connectors:Erp"
        });
        await data.Db.SaveChangesAsync();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Connectors:Erp:TokenUrl"] = "https://login.example.test/token",
            ["Connectors:Erp:ClientId"] = "lumora",
            ["Connectors:Erp:ClientSecret"] = "s3cret",
        }).Build();
        var sender = new RoutedSender(request => request.Uri.ToString() switch
        {
            "https://login.example.test/token" => """{"access_token":"tok-1","expires_in":3600}""",
            "https://erp.example.test/api/rates" => """{"items":[{"code":"R1","label":"Steel","price":{"amount":1}}],"next":"c2"}""",
            "https://erp.example.test/api/rates?cursor=c2" => """{"items":[{"code":"R2","label":"Paint","price":{"amount":2}}],"next":null}""",
            _ => """{"items":[]}"""
        });
        var syncs = Syncs(data, sender, configuration);

        Assert.Equal(1, await syncs.QueueDueAsync(DateTime.UtcNow, default));
        Assert.True(await syncs.SyncNextAsync(default));
        Assert.Equal(["https://login.example.test/token", "https://erp.example.test/api/rates", "https://erp.example.test/api/rates?cursor=c2"],
            sender.Requests.Select(request => request.Uri.ToString()));
        Assert.Equal(("client_credentials", "lumora"), (sender.Requests[0].FormBody!["grant_type"], sender.Requests[0].FormBody!["client_id"]));
        Assert.All(sender.Requests.Skip(1), request => Assert.Equal("Bearer tok-1", request.Headers["Authorization"]));
        Assert.Equal((OntologySourceFileStatus.Indexed, 2), Single(await syncs.ListAsync(data.TenantId, data.Viewer, packId, default)));

        // The cached token is reused; a next link to another host stops the sync.
        var redirected = new RoutedSender(request => request.Uri.Host == "erp.example.test"
            ? """{"items":[{"code":"R1","label":"Steel"}],"next":"https://evil.example.test/rates"}""" : "{}");
        var again = Syncs(data, redirected, configuration);
        Assert.True((await again.SyncNowAsync(data.TenantId, data.Editor, packId, default)).IsSuccess);
        Assert.True(await again.SyncNextAsync(default));
        Assert.DoesNotContain(redirected.Requests, request => request.Uri.Host == "login.example.test");
        var failed = Assert.Single((await again.ListAsync(data.TenantId, data.Viewer, packId, default)).Value!);
        Assert.Contains("another host", failed.ErrorMessage);
        Assert.Equal(OntologySourceFileStatus.Failed, failed.Status);
    }

    [Fact]
    public async Task Webhook_secrets_rotate_and_failed_automations_notify_the_owners()
    {
        using var data = new OntologyEngineTests.DataFixture();
        var secrets = new PlainSecrets();
        var integrations = new OntologyIntegrationService(new OntologyIntegrationRepository(data.Db), secrets, new ConfigurationBuilder().Build());
        await integrations.AddHostAsync(data.TenantId, data.Owner, new("hooks.example.test"), default);
        var created = (await integrations.CreateWebhookAsync(data.TenantId, data.Owner, new("erpHook", "https://hooks.example.test/x", null), default)).Value!;
        var rotated = (await integrations.RotateWebhookSecretAsync(data.TenantId, created.Webhook.Id, default)).Value!;
        Assert.NotEqual(created.SigningSecret, rotated.SigningSecret);
        Assert.Equal(rotated.SigningSecret, secrets.Unprotect((await data.Db.OntologyWebhook.SingleAsync()).ProtectedSecret));
        Assert.False((await integrations.RotateWebhookSecretAsync(data.TenantId, Guid.NewGuid(), default)).IsSuccess);

        var model = Phase8Tests.WorkModel() with
        {
            Automations = [new("brokenRaise", "Broken raise", null, new(OntologyAutomationTriggerKind.Schedule, Cron: "0 8 * * 1"),
                new(OntologyAutomationEffectKind.RunAction, "raiseValue", new Dictionary<string, string> { ["project"] = "P-999", ["amount"] = "1" }))]
        };
        var packId = await PublishAsync(data, model);
        var version = await data.Db.OntologyPackVersion.FirstAsync(item => item.PackId == packId);
        data.Db.Add(new OntologyAutomationRunEntity
        {
            TenantId = data.TenantId,
            PackId = packId,
            VersionId = version.Id,
            AutomationApiName = "brokenRaise",
            TriggerKind = OntologyAutomationTriggerKind.Schedule,
            EffectKind = OntologyAutomationEffectKind.RunAction,
            PrincipalUserId = data.Owner
        });
        await data.Db.SaveChangesAsync();
        var automations = new OntologyAutomationService(new OntologyAutomationRepository(data.Db), new OntologyPackRepository(data.Db),
            new OntologyIntegrationRepository(data.Db), Actions(data, Guid.Empty), OntologyTestServices.Notifier(data.Db), data.Objects(Guid.Empty),
            OntologyTestServices.Access(data.Db, Guid.Empty), new AllowAll(), secrets, new RoutedSender(_ => "{}"),
            NullLogger<OntologyAutomationService>.Instance);
        Assert.True(await automations.RunNextAsync("worker", default));
        data.Db.ChangeTracker.Clear();
        Assert.Equal(OntologyAutomationRunStatus.Failed, (await data.Db.OntologyAutomationRun.SingleAsync()).Status);
        var notice = await data.Db.Notification.SingleAsync(item => item.UserId == data.Owner && item.Title.Contains("Automation failed"));
        Assert.Contains("P-999", notice.Body);
    }

    [Fact]
    public async Task Retention_releases_files_of_agents_archived_longer_than_the_period_only()
    {
        using var data = new OntologyEngineTests.DataFixture();
        var old = new AgentEntity { TenantId = data.TenantId, Name = "Old", Status = AgentStatus.Archived, ArchivedAt = DateTime.UtcNow.AddDays(-40) };
        var recent = new AgentEntity { TenantId = data.TenantId, Name = "Recent", Status = AgentStatus.Archived, ArchivedAt = DateTime.UtcNow.AddDays(-2) };
        var active = new AgentEntity { TenantId = data.TenantId, Name = "Active", Status = AgentStatus.Ready };
        data.Db.AddRange(old, recent, active);
        foreach (var agent in new[] { old, recent, active })
        {
            data.Db.Add(new AgentChatAttachmentEntity { TenantId = data.TenantId, AgentId = agent.Id, UserId = data.Owner, FileName = "a.pdf", ContentType = "application/pdf", Status = AgentChatAttachmentStatus.Attached });
            data.Db.Add(new AgentKnowledgeFileEntity { TenantId = data.TenantId, AgentId = agent.Id, UploadedByUserId = data.Owner, FileName = "k.md", Status = KnowledgeFileStatus.Indexed });
        }
        await data.Db.SaveChangesAsync();
        var attachments = System.Reflection.DispatchProxy.Create<IAgentChatAttachmentService, AttachmentsProxy>();
        var knowledge = new RecordingKnowledge();
        // Phase 14: the period is a per-tenant setting an administrator edits in Settings.
        var other = new AgentEntity { TenantId = Guid.NewGuid(), Name = "Other tenant", Status = AgentStatus.Archived, ArchivedAt = DateTime.UtcNow.AddDays(-400) };
        data.Db.Add(other);
        data.Db.Add(new AgentChatAttachmentEntity { TenantId = other.TenantId, AgentId = other.Id, UserId = data.Owner, FileName = "a.pdf", ContentType = "application/pdf", Status = AgentChatAttachmentStatus.Attached });
        await data.Db.SaveChangesAsync();
        var service = new AgentFileRetentionService(new AgentRetentionRepository(data.Db), attachments, knowledge,
            new Phase12Tests.NoAudit(), NullLogger<AgentFileRetentionService>.Instance);

        Assert.Equal((0, null), ((await service.GetSettingsAsync(data.TenantId, default)).ArchivedAgentFileDays, (await service.GetSettingsAsync(data.TenantId, default)).UpdatedAt));
        Assert.Equal(0, await service.PurgeAsync(DateTime.UtcNow, default));
        Assert.False((await service.UpdateSettingsAsync(data.TenantId, data.Owner, new(-1), default)).IsSuccess);
        Assert.False((await service.UpdateSettingsAsync(data.TenantId, data.Owner, new(AgentFileRetentionService.MaxDays + 1), default)).IsSuccess);
        Assert.True((await service.UpdateSettingsAsync(data.TenantId, data.Owner, new(0), default)).IsSuccess);
        Assert.Equal(0, await service.PurgeAsync(DateTime.UtcNow, default));
        var saved = (await service.UpdateSettingsAsync(data.TenantId, data.Owner, new(30), default)).Value!;
        Assert.Equal(30, saved.ArchivedAgentFileDays);
        Assert.Equal(1, await service.PurgeAsync(DateTime.UtcNow, default));
        // Only this tenant's agent archived longer than 30 days; the other tenant set no period.
        Assert.Equal([old.Id], ((AttachmentsProxy)(object)attachments).Agents);
        Assert.Equal([old.Id], knowledge.Agents);
        Assert.Equal(30, (await service.GetSettingsAsync(data.TenantId, default)).ArchivedAgentFileDays);
    }

    [Fact]
    public async Task Group_files_are_staged_once_for_file_analysis()
    {
        using var fixture = new AgentGroupTests.Fixture();
        await using var db = fixture.NewDb();
        var conversationId = Guid.NewGuid();
        var file = new FileEntity
        {
            TenantId = fixture.TenantId,
            Name = "volume.csv",
            ContentType = "text/csv",
            SizeBytes = 8,
            BlobContainer = "private",
            BlobName = "tenants/x/files/volume.csv",
            ETag = AgentGroupTests.MemoryAttachmentStorage.ETag,
            Status = FileStatus.Available
        };
        fixture.Storage.Blobs[file.BlobName] = ("a,b\n1,2\n"u8.ToArray(), "text/csv");
        db.Add(file);
        db.Add(new AgentGroupAttachmentEntity
        {
            TenantId = fixture.TenantId,
            UserId = fixture.UserId,
            GroupId = Guid.NewGuid(),
            ConversationId = conversationId,
            FileName = "volume.csv",
            ContentType = "text/csv",
            FileId = file.Id,
            File = file,
            SizeBytes = 8,
            Status = AgentChatAttachmentStatus.Attached
        });
        await db.SaveChangesAsync();
        var groupId = (await db.AgentGroupAttachment.SingleAsync()).GroupId;
        var provider = new CountingStaging();
        var staging = new GroupFileStagingService(new AgentGroupAttachmentRepository(db), fixture.Storage, provider, new UnitOfWork(db),
            NullLogger<GroupFileStagingService>.Instance);

        var first = await staging.StageAsync(fixture.TenantId, groupId, conversationId, default);
        var second = await staging.StageAsync(fixture.TenantId, groupId, conversationId, default);
        Assert.Equal("provider-1", Assert.Single(first).ProviderFileId);
        Assert.Equal("provider-1", Assert.Single(second).ProviderFileId);
        Assert.Equal(1, provider.Uploads);
        Assert.Contains(OntologyFunctionApiNamesFilesAnalyze, AgentGroupRunProcessor.GroupFunctions);
    }

    [Fact]
    public async Task Evaluation_schedules_start_one_run_per_due_time_for_the_person_who_set_them()
    {
        using var fixture = new AgentGroupTests.Fixture();
        await using var db = fixture.NewDb();
        var service = new AgentEvaluationService(new AgentEvaluationRepository(db), new AgentRepository(db),
            System.Reflection.DispatchProxy.Create<Lumora.Core.Application.Features.Agents.Access.IAgentAccessService, AgentGroupTests.AccessProxy>(),
            fixture.Provider, null!, null!, OntologyTestServices.Context(db), new AllowAll(),
            NullLogger<AgentEvaluationService>.Instance);
        var agentId = fixture.Dev.Id;
        var model = fixture.Dev.DeploymentModels.First().AiModelDeploymentId;
        var suite = (await service.SaveSuiteAsync(fixture.TenantId, fixture.UserId, agentId, null, new("Nightly", null), default)).Value!;
        await service.SaveCaseAsync(fixture.TenantId, fixture.UserId, agentId, suite.Id, null, new("Ping?", null, ["pong"], null), default);

        Assert.False((await service.SaveScheduleAsync(fixture.TenantId, fixture.UserId, agentId, suite.Id, new("whenever", [model]), default)).IsSuccess);
        Assert.False((await service.SaveScheduleAsync(fixture.TenantId, fixture.UserId, agentId, suite.Id, new("0 6 * * 1", []), default)).IsSuccess);
        var scheduled = (await service.SaveScheduleAsync(fixture.TenantId, fixture.UserId, agentId, suite.Id, new("0 6 * * 1", [model]), default)).Value!;
        Assert.Equal(("0 6 * * 1", DayOfWeek.Monday), (scheduled.ScheduleCron, scheduled.NextScheduledRunAt!.Value.DayOfWeek));

        var later = DateTime.UtcNow.AddDays(15);
        Assert.Equal(1, await service.ScheduleDueAsync(later, default));
        Assert.Equal(0, await service.ScheduleDueAsync(later, default));
        var run = await db.AgentEvaluationRun.SingleAsync();
        Assert.Equal((fixture.UserId, AgentEvaluationRunStatus.Queued, 1), (run.RequestedByUserId, run.Status, run.CaseCount));

        var cleared = (await service.SaveScheduleAsync(fixture.TenantId, fixture.UserId, agentId, suite.Id, new(null, null), default)).Value!;
        Assert.Null(cleared.ScheduleCron);
        Assert.Equal(0, await service.ScheduleDueAsync(later.AddDays(30), default));
    }

    // ---- helpers ----

    private const string OntologyFunctionApiNamesFilesAnalyze = Lumora.Core.Domain.Constants.OntologyFunctionApiNames.FilesAnalyze;

    private static OntologyModel Model()
    {
        var model = Phase8Tests.WorkModel();
        return model with
        {
            Functions = [.. model.Functions, new("pack.scale", "Scale", null, "objects.multiply"), new("pack.stamp", "Stamp", null, "objects.stamp")],
            ActionTypes =
            [
                .. model.ActionTypes,
                new("scaleValue", "Scale value", null, [new("project", "Project", ObjectType: "estimateProject"), new("factor", "Factor", BaseType: OntologyBaseType.Decimal)],
                    [new(OntologyActionRuleKind.CallFunction, Function: "pack.scale", Object: "$project",
                        Values: new Dictionary<string, string> { ["property"] = "contractValue", ["by"] = "$factor" })], OntologyActionConfirmation.None),
                new("stampSubmitted", "Stamp submission", null, [new("project", "Project", ObjectType: "estimateProject")],
                    [new(OntologyActionRuleKind.CallFunction, Function: "pack.stamp", Object: "$project",
                        Values: new Dictionary<string, string> { ["property"] = "submittedOn" })], OntologyActionConfirmation.None),
            ]
        };
    }

    private static (OntologySourceFileStatus, int) Single(Result<IReadOnlyList<ConnectorSyncResponse>> result)
    {
        var sync = Assert.Single(result.Value!);
        return (sync.Status, sync.ObjectCount);
    }

    private static async Task<Guid> PublishAsync(OntologyEngineTests.DataFixture data, OntologyModel model)
    {
        var named = model with { Pack = model.Pack with { ApiName = $"P9_{Guid.NewGuid():N}"[..12] } };
        var file = JsonDocument.Parse(OntologyModelCodec.Serialize(OntologyModelCodec.ToFile(named))).RootElement;
        var imported = await data.Commands(data.Owner).ImportAsync(data.TenantId, data.Owner, new(file), default);
        Assert.True(imported.IsSuccess, imported.Error?.Message);
        var published = await data.Commands(data.Owner).PublishAsync(data.TenantId, data.Owner, imported.Value!.PackId, imported.Value.VersionId, default);
        Assert.True(published.IsSuccess, published.Error?.Message);
        Assert.True((await data.Sources(data.Editor).UploadAsync(data.TenantId, data.Editor, imported.Value.PackId, EstimatesWorkbook.FileName,
            EstimatesWorkbook.Create(), default)).IsSuccess);
        return imported.Value.PackId;
    }

    private static async Task<JsonElement> PropertiesAsync(OntologyEngineTests.DataFixture data, Guid packId, string key)
    {
        data.Db.ChangeTracker.Clear();
        return (await data.Db.OntologyObject.AsNoTracking().SingleAsync(item => item.PackId == packId && item.ObjectType == "estimateProject" && item.PrimaryKey == key))
            .Properties.RootElement.Clone();
    }

    private static OntologyActionService Actions(OntologyEngineTests.DataFixture data, Guid user) => new(
        new OntologyPackRepository(data.Db), new OntologyActionRepository(data.Db), data.Objects(user), OntologyTestServices.Access(data.Db, user),
        [], new UnitOfWork(data.Db), new NoAudit(), OntologyTestServices.Notifier(data.Db), NullLogger<OntologyActionService>.Instance);

    private static OntologyConnectorSyncService Syncs(OntologyEngineTests.DataFixture data, IOntologyOutboundSender sender, IConfiguration configuration) =>
        new(new OntologyIntegrationRepository(data.Db), new OntologyAutomationRepository(data.Db), new OntologyPackRepository(data.Db),
            new OntologyObjectRepository(data.Db), OntologyTestServices.Access(data.Db, Guid.Empty), sender, configuration,
            NullLogger<OntologyConnectorSyncService>.Instance);

    private sealed class NoAudit : Lumora.Core.Application.Features.Audit.Interfaces.IAuditLogWriter
    {
        public Task WriteAsync(Lumora.Core.Application.Features.Audit.Contracts.AuditLogEntry entry, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class PlainSecrets : IOntologySecretProtector
    {
        public string Protect(string secret) => "p:" + secret;
        public string? Unprotect(string protectedSecret) => protectedSecret.StartsWith("p:", StringComparison.Ordinal) ? protectedSecret[2..] : null;
    }

    private sealed class AllowAll : Lumora.Core.Application.Features.Agents.Access.IDelegatedPrincipalService
    {
        public Task<bool> CanContinueAsync(Guid tenantId, Guid userId, IReadOnlyCollection<Guid> agentIds, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class RoutedSender(Func<OutboundRequest, string> respond) : IOntologyOutboundSender
    {
        public List<OutboundRequest> Requests { get; } = [];
        public Task<OutboundResponse> SendAsync(OutboundRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new OutboundResponse(200, respond(request), null));
        }
    }

    private sealed class CountingStaging : IProviderFileStagingClient
    {
        public int Uploads { get; private set; }
        public Task<Result<string>> UploadAsync(byte[] content, string fileName, CancellationToken cancellationToken) =>
            Task.FromResult(Result<string>.Success($"provider-{++Uploads}"));
    }

    public class AttachmentsProxy : System.Reflection.DispatchProxy
    {
        public List<Guid> Agents { get; } = [];
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method?.Name != nameof(IAgentChatAttachmentService.ReleaseForAgentAsync)) throw new NotSupportedException(method?.Name);
            Agents.Add((Guid)args![1]!);
            return Task.FromResult(1);
        }
    }

    private sealed class RecordingKnowledge : IAgentKnowledgeFileDeletionService
    {
        public List<Guid> Agents { get; } = [];
        public Task<Result> DeleteAsync(DeleteAgentKnowledgeFileCommand command, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Result> DeleteForRetentionAsync(Guid tenantId, Guid agentId, Guid knowledgeFileId, CancellationToken cancellationToken)
        {
            if (!Agents.Contains(agentId)) Agents.Add(agentId);
            return Task.FromResult(Result.Success());
        }
    }
}
