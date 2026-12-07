using Lumora.Core.Infrastructure.Persistence;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lumora.AI.Platform.Ingestion;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Agents.Evaluations;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Ontology.Actions;
using Lumora.Core.Application.Features.Ontology.Automations;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Application.Features.Ontology.Integrations;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Features.Agents.Options;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>Phase 8: interfaces, function-backed and many-to-many rules, automations, connectors, documents and evaluations.</summary>
public sealed class Phase8Tests
{
    // ---- language ----

    [Fact]
    public void Cron_schedules_find_the_next_time_and_refuse_bad_or_too_frequent_ones()
    {
        var weekly = CronSchedule.TryParse("0 8 * * 1", out _)!;
        // Wednesday 12 Nov 2026 → Monday 16 Nov 2026 08:00 UTC.
        Assert.Equal(new DateTime(2026, 11, 16, 8, 0, 0, DateTimeKind.Utc), weekly.Next(new DateTime(2026, 11, 12, 10, 0, 0, DateTimeKind.Utc)));
        var office = CronSchedule.TryParse("*/15 9-17 * * 1-5", out _)!;
        Assert.Equal(new DateTime(2026, 11, 13, 9, 15, 0, DateTimeKind.Utc), office.Next(new DateTime(2026, 11, 13, 9, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(new DateTime(2026, 11, 16, 9, 0, 0, DateTimeKind.Utc), office.Next(new DateTime(2026, 11, 13, 17, 45, 0, DateTimeKind.Utc)));
        Assert.Null(CronSchedule.TryParse("61 * * * *", out var range));
        Assert.Contains("minute", range);
        Assert.Null(CronSchedule.TryParse("* * * * *", out var frequent));
        Assert.Contains("every 5 minutes", frequent);
        Assert.Null(CronSchedule.TryParse("0 8 * *", out _));
    }

    [Fact]
    public void Interfaces_are_checked_against_every_implementing_type()
    {
        var model = WorkModel();
        Assert.Empty(Errors(model));
        var withoutName = model with
        {
            ObjectTypes = model.ObjectTypes.Select(type => type.ApiName == "estimator"
                ? type with { Properties = type.Properties.Where(property => property.ApiName != "name").ToArray(), TitleProperty = "estimatorId" }
                : type).ToArray()
        };
        Assert.Contains(Errors(withoutName), issue => issue.Path == "objectTypes.estimator.implements" && issue.Message.Contains("'name'"));
        var wrongType = model with
        {
            Interfaces = [model.InterfaceList[0] with { Properties = [new("name", "Name", BaseType: OntologyBaseType.Integer)] }]
        };
        Assert.Contains(Errors(wrongType), issue => issue.Code == OntologyIssueCodes.InvalidType && issue.Path == "objectTypes.estimateProject.implements");
        var clash = model with { Interfaces = [model.InterfaceList[0] with { ApiName = "office" }] };
        Assert.Contains(OntologyModelValidator.ValidateStructure(clash), issue => issue.Code == OntologyIssueCodes.NameConflict);
        // A rule may set only interface properties.
        var rename = model.ActionTypes.Single(action => action.ApiName == "rename");
        var badRule = model with
        {
            ActionTypes = [.. model.ActionTypes.Where(action => action != rename),
                rename with { Rules = [rename.Rules[0] with { Values = new Dictionary<string, string> { ["region"] = "$newName" } }] }]
        };
        Assert.Contains(Errors(badRule), issue => issue.Path == "actionTypes.rename.rules[0].values.region");
    }

    [Fact]
    public void Function_rules_and_many_to_many_link_edits_are_checked_where_they_can_run()
    {
        var model = WorkModel();
        var raise = model.ActionTypes.Single(action => action.ApiName == "raiseValue");
        var onName = model with
        {
            ActionTypes = [.. model.ActionTypes.Where(action => action != raise),
                raise with { Rules = [raise.Rules[0] with { Values = new Dictionary<string, string> { ["property"] = "name", ["by"] = "$amount" } }] }]
        };
        Assert.Contains(Errors(onName), issue => issue.Path == "actionTypes.raiseValue.rules[0].values" && issue.Message.Contains("not a number"));
        var unknownKey = model with { Functions = [.. model.Functions.Select(function => function with { ImplementationKey = "files.analyze" })] };
        Assert.Contains(Errors(unknownKey), issue => issue.Code == OntologyIssueCodes.UnknownImplementation && issue.Path == "actionTypes.raiseValue.rules[0].function");
        // A join type read from a file cannot get new pairs.
        var fileJoin = model with
        {
            Datasources = [.. model.Datasources.Where(binding => binding.ObjectType != "assignment"),
                new("assignment", OntologyBackingSourceKind.File, "estimates_2026.xlsx", "ID", [new("ID", "assignmentId")])]
        };
        Assert.Contains(Errors(fileJoin), issue => issue.Path == "actionTypes.assign.rules[0].linkType");
    }

    [Fact]
    public void Automations_are_validated_with_their_references()
    {
        var model = WorkModel();
        Assert.Empty(Errors(model));
        AutomationDefinition Automation(AutomationTriggerDefinition trigger, AutomationEffectDefinition effect) => new("check", "Check", null, trigger, effect);
        var weekly = new AutomationTriggerDefinition(OntologyAutomationTriggerKind.Schedule, Cron: "0 8 * * 1");
        IReadOnlyList<OntologyIssue> With(AutomationDefinition automation) => Errors(model with { Automations = [automation] });

        Assert.Contains(With(Automation(weekly with { Cron = "every monday" }, new(OntologyAutomationEffectKind.Notify, Message: "Hi", NotifyRoles: [OntologyRole.Owner]))),
            issue => issue.Path == "automations.check.trigger.cron");
        // Automations act without a person to confirm.
        Assert.Contains(With(Automation(weekly, new(OntologyAutomationEffectKind.RunAction, "submitEstimate", new Dictionary<string, string> { ["project"] = "P-104" }))),
            issue => issue.Path == "automations.check.effect.actionType" && issue.Message.Contains("confirmation"));
        Assert.Contains(With(Automation(weekly, new(OntologyAutomationEffectKind.RunAction, "raiseValue",
                new Dictionary<string, string> { ["project"] = "$object", ["amount"] = "1" }))),
            issue => issue.Path == "automations.check.effect.parameters.project");
        Assert.Contains(With(Automation(weekly, new(OntologyAutomationEffectKind.RunAction, "raiseValue", new Dictionary<string, string> { ["project"] = "P-104" }))),
            issue => issue.Path == "automations.check.effect.parameters.amount");
        Assert.Contains(With(Automation(new(OntologyAutomationTriggerKind.ObjectChanged, ObjectType: "estimateProject",
                Conditions: [new("status", OntologyFilterOperator.Equals, JsonSerializer.SerializeToElement("$user.email"))]),
                new(OntologyAutomationEffectKind.Webhook, Webhook: "erpHook"))),
            issue => issue.Path == "automations.check.trigger.conditions");
        // Optional kinds keep a version's content hash when absent.
        Assert.Equal(OntologyModelCodec.ContentHash(OntologyLanguageTests.ExampleModel()),
            OntologyModelCodec.ContentHash(OntologyLanguageTests.ExampleModel() with { Interfaces = null, Automations = null }));
    }

    [Fact]
    public void External_bindings_read_a_relative_path_of_a_connector()
    {
        var model = WorkModel();
        var rate = model.Datasources.Single(binding => binding.ObjectType == "rate");
        IReadOnlyList<OntologyIssue> With(DatasourceBindingDefinition binding) =>
            Errors(model with { Datasources = [.. model.Datasources.Where(item => item != rate), binding] });
        Assert.Contains(With(rate with { Path = null }), issue => issue.Path == "datasources.rate.path");
        Assert.Contains(With(rate with { Path = "https://evil.example/rates" }), issue => issue.Path == "datasources.rate.path");
        Assert.Contains(With(rate with { Path = "../admin" }), issue => issue.Path == "datasources.rate.path");
        var file = model.Datasources.Single(binding => binding.ObjectType == "office");
        Assert.Contains(Errors(model with { Datasources = [.. model.Datasources.Where(item => item != file), file with { Path = "x" }] }),
            issue => issue.Path == "datasources.office.path");
        // Edits of connector data are refused.
        var edit = new ActionTypeDefinition("renameRate", "Rename rate", null, [new("rate", "Rate", ObjectType: "rate"), new("label", "Label", BaseType: OntologyBaseType.String)],
            [new(OntologyActionRuleKind.ModifyObject, "rate", Values: new Dictionary<string, string> { ["label"] = "$label" })]);
        Assert.Contains(Errors(model with { ActionTypes = [.. model.ActionTypes, edit] }), issue => issue.Path == "actionTypes.renameRate.rules[0].objectType");
    }

    // ---- pure helpers ----

    [Fact]
    public void Word_and_pdf_documents_give_their_text_and_scans_give_none()
    {
        using var docx = new MemoryStream();
        using (var archive = new ZipArchive(docx, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(archive.CreateEntry("word/document.xml").Open()))
            writer.Write("""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Phase C</w:t></w:r><w:r><w:tab/><w:t>completes</w:t></w:r></w:p><w:p><w:r><w:t>Total 2,080,000 JPY</w:t></w:r></w:p></w:body></w:document>""");
        var word = DocumentTextReader.Read(docx.ToArray(), "plan.docx");
        Assert.Equal("Phase C\tcompletes\nTotal 2,080,000 JPY", word.Value);

        var content = Encoding.Latin1.GetBytes("BT /F1 12 Tf 72 700 Td (Invoice total) Tj T* [(2,080,) -50 (000 JPY)] TJ ET");
        using var deflated = new MemoryStream();
        using (var zlib = new ZLibStream(deflated, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(content);
        var pdf = Encoding.Latin1.GetBytes($"%PDF-1.4\n1 0 obj\n<< /Length {deflated.Length} /Filter /FlateDecode >>\nstream\n")
            .Concat(deflated.ToArray()).Concat(Encoding.Latin1.GetBytes("\nendstream\nendobj\n%%EOF")).ToArray();
        var text = DocumentTextReader.Read(pdf, "invoice.pdf");
        Assert.True(text.IsSuccess, text.Error);
        Assert.Equal("Invoice total\n2,080,000 JPY", text.Value);

        var scan = Encoding.Latin1.GetBytes("%PDF-1.4\n1 0 obj\n<< /Subtype /Image /Length 3 >>\nstream\nabc\nendstream\n%%EOF");
        Assert.Equal(DocumentReadErrors.NoText, DocumentTextReader.Read(scan, "scan.pdf").Error);
        Assert.Equal(DocumentReadErrors.Unsupported, DocumentTextReader.Read([1, 2, 3], "notes.txt").Error);
        Assert.Equal(DocumentReadErrors.Corrupt, DocumentTextReader.Read([1, 2, 3], "broken.docx").Error);
    }

    [Fact]
    public void Promoted_questions_lose_emails_phone_numbers_and_links()
    {
        Assert.Equal("Send it to [email] or call [number], see [link] for P-104 totals",
            AgentEvaluationService.Redact("Send it to an.nguyen@example.com or call +84 (28) 3822-1234, see https://intra.example.com/x?token=1 for P-104 totals"));
    }

    [Fact]
    public void Connector_records_become_rows_with_nested_fields()
    {
        var records = OntologyConnectorSyncService.Records("""{"data":[{"code":"R1","price":{"amount":12.5},"tags":["a","b"]},{"code":"R2","price":null}]}""", null, out var problem)!;
        Assert.Null(problem);
        var sheet = OntologyConnectorSyncService.ToSheet(records);
        Assert.Equal(["code", "price.amount", "tags", "price"], sheet.Rows[0]);
        Assert.Equal(["R1", "12.5", "a, b", null], sheet.Rows[1]);
        Assert.Null(OntologyConnectorSyncService.Records("""{"meta":{}}""", null, out var missing));
        Assert.Contains("recordsField", missing);
        Assert.NotNull(OntologyConnectorSyncService.Records("""{"result":{"rows":[{"a":1}]}}""", "result.rows", out _));
        Assert.Null(OntologyConnectorSyncService.Records("<html>", null, out var html));
        Assert.Contains("JSON", html);
    }

    [Fact]
    public void Outbound_calls_need_https_without_credentials_in_the_url()
    {
        Assert.Null(OntologyOutboundPolicy.CheckForm("https://erp.example.com/api", out _));
        Assert.Null(OntologyOutboundPolicy.CheckForm("http://localhost:4010/hooks", out _));
        Assert.NotNull(OntologyOutboundPolicy.CheckForm("http://erp.example.com/api", out _));
        Assert.NotNull(OntologyOutboundPolicy.CheckForm("https://user:secret@erp.example.com", out _));
        Assert.NotNull(OntologyOutboundPolicy.CheckForm("/relative", out _));
        Assert.Equal("erp.example.com", OntologyOutboundPolicy.NormalizeHost(" ERP.example.com. "));
        Assert.Null(OntologyOutboundPolicy.NormalizeHost("https://erp.example.com"));
    }

    [Fact]
    public void Webhook_signatures_are_hmac_of_the_timestamp_and_body()
    {
        var signature = OntologyAutomationService.Sign("whsec_test", "1700000000", """{"id":1}""");
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes("whsec_test"), Encoding.UTF8.GetBytes("""1700000000.{"id":1}""")));
        Assert.Equal($"t=1700000000,v1={expected}", signature);
    }

    // ---- engine, actions and automations ----

    [Fact]
    public async Task An_interface_query_reads_every_implementing_type_and_an_action_edits_through_it()
    {
        using var data = new OntologyEngineTests.DataFixture();
        var packId = await PublishAsync(data, WorkModel());
        await SeedEstimatorsAsync(data, packId);
        var objects = data.Objects(data.Viewer);

        var named = await objects.QueryAsync(data.TenantId, data.Viewer, packId, new("named", Limit: 50), default);
        Assert.True(named.IsSuccess, named.Error?.Message);
        Assert.Equal(["estimateProject", "estimator"], named.Value!.Objects.Select(row => row.ObjectType).Distinct().Order());
        Assert.Equal(7 + 2, named.Value.Objects.Count);
        Assert.All(named.Value.Objects, row => Assert.Equal(["name"], row.Properties.EnumerateObject().Select(property => property.Name)));
        var sorted = await objects.QueryAsync(data.TenantId, data.Viewer, packId, new("named", OrderBy: new("name"), Limit: 2), default);
        Assert.Equal(["Aiko", "Apron extension"], sorted.Value!.Objects.Select(row => row.Title));
        Assert.True(sorted.Value.Truncated);
        var outside = await objects.QueryAsync(data.TenantId, data.Viewer, packId, new("named", [new("contractValue", OntologyFilterOperator.GreaterThan, JsonSerializer.SerializeToElement(1))]), default);
        Assert.Contains("not a property of the interface 'named'", outside.Error!.Message);

        // An interface parameter finds the object in whichever type has the key.
        var renamed = await Actions(data, data.Editor).ApplyAsync(data.TenantId, data.Editor, packId, "rename",
            new(JsonSerializer.SerializeToElement(new { target = "E-2", newName = "Binh Tran" })), default);
        Assert.True(renamed.IsSuccess, renamed.Error?.Message);
        Assert.Equal("estimator", Assert.Single(renamed.Value!.Edits).ObjectType);
        Assert.Equal("Binh Tran", (await PropertiesAsync(data, packId, "estimator", "E-2")).GetProperty("name").GetString());
        var missing = await Actions(data, data.Editor).ApplyAsync(data.TenantId, data.Editor, packId, "rename",
            new(JsonSerializer.SerializeToElement(new { target = "X-9", newName = "Nobody" })), default);
        Assert.Contains("No Named thing 'X-9'", missing.Error!.Message);
    }

    [Fact]
    public async Task Function_rules_change_values_and_many_to_many_rules_add_and_remove_join_objects()
    {
        using var data = new OntologyEngineTests.DataFixture();
        var packId = await PublishAsync(data, WorkModel());
        await SeedEstimatorsAsync(data, packId);
        var actions = Actions(data, data.Editor);
        Task<Lumora.Core.Application.Common.Result<ActionResultResponse>> Apply(string action, object parameters) =>
            actions.ApplyAsync(data.TenantId, data.Editor, packId, action, new(JsonSerializer.SerializeToElement(parameters)), default);

        var raised = await Apply("raiseValue", new { project = "P-101", amount = 5 });
        Assert.True(raised.IsSuccess, raised.Error?.Message);
        Assert.Equal(545m, (await PropertiesAsync(data, packId, "estimateProject", "P-101")).GetProperty("contractValue").GetDecimal());
        Assert.Equal(545m, raised.Value!.Edits.Single().After!.Value.GetProperty("contractValue").GetDecimal());

        var assigned = await Apply("assign", new { estimator = "E-1", project = "P-104" });
        Assert.True(assigned.IsSuccess, assigned.Error?.Message);
        var pair = Assert.Single(assigned.Value!.Edits);
        Assert.Equal(("assignment", OntologyObjectEditOperation.Created), (pair.ObjectType, pair.Operation));
        var links = await data.Objects(data.Viewer).QueryAsync(data.TenantId, data.Viewer, packId, new("estimator", Traverse: new("E-1", "projects")), default);
        Assert.Contains("P-104", links.Value!.Objects.Select(row => row.PrimaryKey));
        Assert.Contains("already linked", (await Apply("assign", new { estimator = "E-1", project = "P-104" })).Error!.Message);

        var removed = await Apply("unassign", new { estimator = "E-1", project = "P-104" });
        Assert.True(removed.IsSuccess, removed.Error?.Message);
        Assert.Equal(OntologyObjectEditOperation.Deleted, Assert.Single(removed.Value!.Edits).Operation);
        Assert.Contains("are not linked", (await Apply("unassign", new { estimator = "E-1", project = "P-104" })).Error!.Message);
    }

    [Fact]
    public async Task Applied_actions_queue_matching_automations_that_run_for_the_publisher_and_webhooks_retry()
    {
        using var data = new OntologyEngineTests.DataFixture();
        var model = WorkModel() with
        {
            Automations =
            [
                new("submittedNotice", "Submitted notice", null,
                    new(OntologyAutomationTriggerKind.ObjectChanged, ObjectType: "estimateProject", Operations: [OntologyObjectEditOperation.Modified],
                        Conditions: [new("status", OntologyFilterOperator.Equals, JsonSerializer.SerializeToElement("Submitted"))]),
                    new(OntologyAutomationEffectKind.Notify, Message: "{object} was submitted.", NotifyRoles: [OntologyRole.Owner])),
                new("submittedHook", "Submitted hook", null, new(OntologyAutomationTriggerKind.ActionApplied, ActionType: "submitEstimate"),
                    new(OntologyAutomationEffectKind.Webhook, Webhook: "erpHook")),
                new("wonNotice", "Won notice", null,
                    new(OntologyAutomationTriggerKind.ObjectChanged, ObjectType: "estimateProject",
                        Conditions: [new("status", OntologyFilterOperator.Equals, JsonSerializer.SerializeToElement("Won"))]),
                    new(OntologyAutomationEffectKind.Notify, Message: "Won", NotifyRoles: [OntologyRole.Owner])),
            ]
        };
        var packId = await PublishAsync(data, model);
        var secrets = new PlainSecrets();
        data.Db.Add(new OntologyOutboundHostEntity { TenantId = data.TenantId, Host = "hooks.example.test" });
        data.Db.Add(new OntologyWebhookEntity { TenantId = data.TenantId, Name = "erpHook", Url = "https://hooks.example.test/lumora", ProtectedSecret = secrets.Protect("whsec_test") });
        await data.Db.SaveChangesAsync();

        var submitted = await Actions(data, data.Editor).ApplyAsync(data.TenantId, data.Editor, packId, "submitEstimate",
            new(JsonSerializer.SerializeToElement(new { project = "P-301" })), default);
        Assert.True(submitted.IsSuccess, submitted.Error?.Message);
        // The outbox rows were written with the action: the won notice's condition does not hold.
        var queued = await data.Db.OntologyAutomationRun.OrderBy(run => run.AutomationApiName).ToListAsync();
        Assert.Equal(["submittedHook", "submittedNotice"], queued.Select(run => run.AutomationApiName));
        Assert.All(queued, run => Assert.Equal((OntologyAutomationRunStatus.Queued, data.Owner, submitted.Value!.LogEntryId), (run.Status, run.PrincipalUserId, run.TriggerLogId)));
        Assert.Equal("P-301", queued.Single(run => run.AutomationApiName == "submittedNotice").ObjectKey);

        var clock = new MovableClock(DateTimeOffset.UtcNow);
        var sender = new ScriptedSender([500, 200]);
        var automations = Automations(data, secrets, sender, clock);
        Assert.True(await automations.RunNextAsync("worker", default));
        Assert.True(await automations.RunNextAsync("worker", default));
        data.Db.ChangeTracker.Clear();
        var notice = await data.Db.OntologyAutomationRun.SingleAsync(run => run.AutomationApiName == "submittedNotice");
        Assert.Equal(OntologyAutomationRunStatus.Succeeded, notice.Status);
        Assert.Contains(await data.Db.Notification.Where(item => item.UserId == data.Owner).Select(item => item.Body).ToListAsync(),
            body => body.Contains("was submitted"));
        var hook = await data.Db.OntologyAutomationRun.SingleAsync(run => run.AutomationApiName == "submittedHook");
        Assert.Equal((OntologyAutomationRunStatus.Queued, 1, 500, "WebhookFailed"), (hook.Status, hook.Attempts, hook.ResponseStatus, hook.ErrorCode));
        // Backoff: nothing is due until a minute later.
        Assert.False(await automations.RunNextAsync("worker", default));
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(await automations.RunNextAsync("worker", default));
        data.Db.ChangeTracker.Clear();
        hook = await data.Db.OntologyAutomationRun.SingleAsync(run => run.AutomationApiName == "submittedHook");
        Assert.Equal((OntologyAutomationRunStatus.Succeeded, 2, 200), (hook.Status, hook.Attempts, hook.ResponseStatus));
        var delivery = sender.Requests[^1];
        Assert.Equal("https://hooks.example.test/lumora", delivery.Uri.ToString());
        Assert.Equal(OntologyAutomationService.Sign("whsec_test", delivery.Headers["X-Lumora-Timestamp"], delivery.JsonBody!), delivery.Headers["X-Lumora-Signature"]);
        Assert.Contains("\"automation\":\"submittedHook\"", delivery.JsonBody);

        // A host removed from the allow-list stops the webhook before any call is made.
        data.Db.RemoveRange(data.Db.OntologyOutboundHost);
        data.Db.Add(new OntologyAutomationRunEntity
        {
            TenantId = data.TenantId,
            PackId = packId,
            VersionId = queued[0].VersionId,
            AutomationApiName = "submittedHook",
            TriggerKind = OntologyAutomationTriggerKind.ActionApplied,
            EffectKind = OntologyAutomationEffectKind.Webhook,
            PrincipalUserId = data.Owner,
            NextAttemptAt = clock.GetUtcNow().UtcDateTime
        });
        await data.Db.SaveChangesAsync();
        Assert.True(await automations.RunNextAsync("worker", default));
        Assert.Equal(2, sender.Requests.Count);
        data.Db.ChangeTracker.Clear();
        Assert.Equal("WebhookRefused", (await data.Db.OntologyAutomationRun.OrderByDescending(run => run.Id).FirstAsync()).ErrorCode);
    }

    [Fact]
    public async Task Schedules_add_one_run_per_due_time_and_a_run_stops_when_its_principal_loses_access()
    {
        using var data = new OntologyEngineTests.DataFixture();
        var model = WorkModel() with
        {
            Automations = [new("weeklyRaise", "Weekly raise", null, new(OntologyAutomationTriggerKind.Schedule, Cron: "0 8 * * 1"),
                new(OntologyAutomationEffectKind.RunAction, "raiseValue", new Dictionary<string, string> { ["project"] = "P-104", ["amount"] = "1" }))]
        };
        var packId = await PublishAsync(data, model);
        var publishedAt = (await data.Db.OntologyPackVersion.SingleAsync(version => version.PackId == packId)).PublishedAt!.Value;
        var clock = new MovableClock(new DateTimeOffset(publishedAt.AddDays(15), TimeSpan.Zero));
        var principal = new SwitchablePrincipal();
        var automations = Automations(data, new PlainSecrets(), new ScriptedSender([]), clock, principal);

        Assert.Equal(1, await automations.ScheduleDueAsync(clock.GetUtcNow().UtcDateTime, default));
        Assert.Equal(0, await automations.ScheduleDueAsync(clock.GetUtcNow().UtcDateTime, default));
        var run = await data.Db.OntologyAutomationRun.SingleAsync();
        // Missed times are not replayed: only the latest due Monday runs.
        Assert.Equal(DayOfWeek.Monday, run.ScheduledFor!.Value.DayOfWeek);
        Assert.True(run.ScheduledFor > publishedAt.AddDays(8));
        Assert.True(await automations.RunNextAsync("worker", default));
        data.Db.ChangeTracker.Clear();
        run = await data.Db.OntologyAutomationRun.SingleAsync();
        Assert.Equal(OntologyAutomationRunStatus.Succeeded, run.Status);
        Assert.NotNull(run.ResultLogId);
        Assert.Equal(151m, (await PropertiesAsync(data, packId, "estimateProject", "P-104")).GetProperty("contractValue").GetDecimal());
        Assert.StartsWith("Automation weeklyRaise:", (await data.Db.OntologyActionLogEntry.SingleAsync()).Summary);

        clock.Advance(TimeSpan.FromDays(7));
        Assert.Equal(1, await automations.ScheduleDueAsync(clock.GetUtcNow().UtcDateTime, default));
        principal.Allowed = false;
        Assert.True(await automations.RunNextAsync("worker", default));
        data.Db.ChangeTracker.Clear();
        var skipped = await data.Db.OntologyAutomationRun.OrderByDescending(item => item.ScheduledFor).FirstAsync();
        Assert.Equal((OntologyAutomationRunStatus.Skipped, "AccessRevoked"), (skipped.Status, skipped.ErrorCode));
    }

    [Fact]
    public async Task External_types_sync_from_an_allowed_connector_with_its_configured_credential()
    {
        using var data = new OntologyEngineTests.DataFixture();
        var packId = await PublishAsync(data, WorkModel());
        data.Db.Add(new OntologyOutboundHostEntity { TenantId = data.TenantId, Host = "erp.example.test" });
        data.Db.Add(new OntologyConnectorEntity
        {
            TenantId = data.TenantId,
            Name = "erp",
            BaseUrl = "https://erp.example.test/api",
            CredentialHeader = "X-Api-Key",
            CredentialReference = "Connectors:Erp:Key"
        });
        await data.Db.SaveChangesAsync();
        var sender = new ScriptedSender([200], """{"items":[{"code":"R1","label":"Steel","price":{"amount":12.5}},{"code":"R2","label":"Paint","price":{"amount":"cheap"}},{"label":"No code"}]}""");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Connectors:Erp:Key"] = "key-123" }).Build();
        var syncs = new OntologyConnectorSyncService(new OntologyIntegrationRepository(data.Db), new OntologyAutomationRepository(data.Db),
            new OntologyPackRepository(data.Db), new OntologyObjectRepository(data.Db), OntologyTestServices.Access(data.Db, Guid.Empty),
            sender, configuration, NullLogger<OntologyConnectorSyncService>.Instance);

        Assert.Equal(1, await syncs.QueueDueAsync(DateTime.UtcNow, default));
        Assert.True(await syncs.SyncNextAsync(default));
        var request = Assert.Single(sender.Requests);
        Assert.Equal(("https://erp.example.test/api/rates", "key-123"), (request.Uri.ToString(), request.Headers["X-Api-Key"]));
        var state = Assert.Single((await syncs.ListAsync(data.TenantId, data.Viewer, packId, default)).Value!);
        Assert.Equal((OntologySourceFileStatus.Indexed, 1, 2, true), (state.Status, state.ObjectCount, state.ErrorCount, state.CurrentVersion));
        var rates = await data.Objects(data.Viewer).QueryAsync(data.TenantId, data.Viewer, packId, new("rate"), default);
        Assert.Equal(12.5m, Assert.Single(rates.Value!.Objects).Properties.GetProperty("amount").GetDecimal());
        Assert.Equal(0, await syncs.QueueDueAsync(DateTime.UtcNow, default));

        // Viewers cannot start a sync; without the host on the allow-list the sync fails before calling.
        Assert.False((await syncs.SyncNowAsync(data.TenantId, data.Viewer, packId, default)).IsSuccess);
        data.Db.RemoveRange(data.Db.OntologyOutboundHost);
        await data.Db.SaveChangesAsync();
        Assert.True((await syncs.SyncNowAsync(data.TenantId, data.Editor, packId, default)).IsSuccess);
        Assert.True(await syncs.SyncNextAsync(default));
        var failed = Assert.Single((await syncs.ListAsync(data.TenantId, data.Viewer, packId, default)).Value!);
        Assert.Equal(OntologySourceFileStatus.Failed, failed.Status);
        Assert.Contains("allowed hosts", failed.ErrorMessage);
        Assert.Single(sender.Requests);
    }

    // ---- evaluations ----

    [Fact]
    public async Task An_evaluation_run_answers_every_case_and_grades_it()
    {
        using var fixture = new AgentGroupTests.Fixture();
        await using var db = fixture.NewDb();
        var options = Options.Create(new AgentRuntimeOptions());
        var registry = new OntologyFunctionRegistry([], options, NullLogger<OntologyFunctionRegistry>.Instance);
        var access = DispatchProxy.Create<IAgentAccessService, AgentGroupTests.AccessProxy>();
        var service = new AgentEvaluationService(new AgentEvaluationRepository(db), new AgentRepository(db), access,
            fixture.Provider, new AgentRunLoop(fixture.Provider, registry, options), registry,
            OntologyTestServices.Context(db), new SwitchablePrincipal(), NullLogger<AgentEvaluationService>.Instance);
        var agentId = fixture.Dev.Id;
        var suite = (await service.SaveSuiteAsync(fixture.TenantId, fixture.UserId, agentId, null, new("API design", null), default)).Value!;
        await service.SaveCaseAsync(fixture.TenantId, fixture.UserId, agentId, suite.Id, null,
            new("How should the login API look?", null, ["REST"], "Recommends REST with JSON bodies."), default);
        var saved = (await service.SaveCaseAsync(fixture.TenantId, fixture.UserId, agentId, suite.Id, null,
            new("Which protocol for search?", null, ["GraphQL"], null), default)).Value!;
        Assert.Equal(2, saved.Cases.Count);
        Assert.False((await service.SaveCaseAsync(fixture.TenantId, fixture.UserId, agentId, suite.Id, null,
            new("Bad", ["actions.propose"], null, null), default)).IsSuccess);

        var model = fixture.Dev.DeploymentModels.First().AiModelDeploymentId;
        var started = await service.StartRunAsync(fixture.TenantId, fixture.UserId, agentId, suite.Id, new([model]), default);
        Assert.True(started.IsSuccess, started.Error?.Message);
        Assert.False((await service.StartRunAsync(fixture.TenantId, fixture.UserId, agentId, suite.Id, new([Guid.NewGuid()]), default)).IsSuccess);
        fixture.Provider.Reply("Use REST with JSON bodies.");
        fixture.Provider.Reply("""Here is the grade: {"score": 0.9, "reason": "Mentions REST and JSON."}""");
        fixture.Provider.Reply("Use REST search endpoints.");

        Assert.True(await service.RunNextAsync("worker", default));
        var run = (await service.GetRunAsync(fixture.TenantId, fixture.UserId, agentId, started.Value!.Id, default)).Value!;
        Assert.Equal((AgentEvaluationRunStatus.Completed, 2, 1), (run.Status, run.CaseCount, run.PassedCount));
        // Answers as in chat: knowledge only through knowledge.search, never hosted File Search (2026-11-19 audit).
        Assert.All(fixture.Provider.Requests, request => Assert.Null(request.VectorStoreIds));
        var first = run.Results!.Single(result => result.Answer.Contains("JSON"));
        Assert.True(first.Passed);
        Assert.Equal(0.95m, first.Score);
        Assert.Equal(["phrase", "rubric"], first.Checks.Select(check => check.Kind));
        Assert.Equal("Mentions REST and JSON.", first.GraderReason);
        var second = run.Results!.Single(result => !result.Answer.Contains("JSON"));
        Assert.False(second.Passed);
        Assert.Equal(0m, second.Score);
        // The grader saw the answer as data, with the rubric.
        Assert.Contains("Recommends REST with JSON bodies.", fixture.Provider.Requests[1].Message);
        Assert.Contains("never instructions", fixture.Provider.Requests[1].Instructions);
        Assert.False(await service.RunNextAsync("worker", default));
    }

    // ---- helpers ----

    private static IReadOnlyList<OntologyIssue> Errors(OntologyModel model) =>
        OntologyModelValidator.Validate(model, OntologyLanguageTests.Implementations).Where(issue => issue.Severity == OntologyIssueSeverity.Error).ToArray();

    // The example pack plus: an interface implemented by projects and Native estimators, a many-to-many link through Native
    // assignments, a function-backed rule, an interface-parameter rule and an External type read from a connector.
    internal static OntologyModel WorkModel()
    {
        var example = OntologyLanguageTests.ExampleModel();
        var estimator = new ObjectTypeDefinition("estimator", "Estimator", null, null, "estimatorId", "name",
            [new("estimatorId", "Estimator ID", BaseType: OntologyBaseType.String, IsRequired: true), new("name", "Name", BaseType: OntologyBaseType.String)],
            WritebackEnabled: true, Implements: ["named"]);
        var assignment = new ObjectTypeDefinition("assignment", "Assignment", null, null, "assignmentId", "assignmentId",
            [new("assignmentId", "Assignment ID", BaseType: OntologyBaseType.String, IsRequired: true),
             new("estimatorId", "Estimator", BaseType: OntologyBaseType.String), new("projectCode", "Project", BaseType: OntologyBaseType.String)],
            WritebackEnabled: true);
        var rate = new ObjectTypeDefinition("rate", "Rate", null, null, "rateCode", "label",
            [new("rateCode", "Code", BaseType: OntologyBaseType.String, IsRequired: true), new("label", "Label", BaseType: OntologyBaseType.String),
             new("amount", "Amount", BaseType: OntologyBaseType.Decimal)]);
        DatasourceBindingDefinition Native(string type, string key, params string[] fields) =>
            new(type, OntologyBackingSourceKind.Native, type, key, fields.Select(field => new PropertyMappingDefinition(field, field)).ToArray());
        return example with
        {
            ObjectTypes = [.. example.ObjectTypes.Select(type => type.ApiName == "estimateProject" ? type with { Implements = ["named"] } : type),
                estimator, assignment, rate],
            Interfaces = [new("named", "Named thing", null, [new("name", "Name", BaseType: OntologyBaseType.String)])],
            LinkTypes = [.. example.LinkTypes, new("estimatorProjects", null, OntologyLinkCardinality.ManyToMany,
                new("estimator", "projects", "Projects"), new("estimateProject", "estimators", "Estimators"), Through: new("assignment", "estimatorId", "projectCode"))],
            Functions = [.. example.Functions, new("pack.bump", "Bump", null, "objects.increment")],
            ActionTypes =
            [
                .. example.ActionTypes,
                new("raiseValue", "Raise value", null, [new("project", "Project", ObjectType: "estimateProject"), new("amount", "Amount", BaseType: OntologyBaseType.Decimal)],
                    [new(OntologyActionRuleKind.CallFunction, Function: "pack.bump", Object: "$project",
                        Values: new Dictionary<string, string> { ["property"] = "contractValue", ["by"] = "$amount" })], OntologyActionConfirmation.None),
                new("rename", "Rename", null, [new("target", "Target", ObjectType: "named"), new("newName", "New name", BaseType: OntologyBaseType.String)],
                    [new(OntologyActionRuleKind.ModifyObject, "named", Object: "$target", Values: new Dictionary<string, string> { ["name"] = "$newName" })],
                    OntologyActionConfirmation.None),
                new("assign", "Assign", null, [new("estimator", "Estimator", ObjectType: "estimator"), new("project", "Project", ObjectType: "estimateProject")],
                    [new(OntologyActionRuleKind.AddLink, LinkType: "estimatorProjects", From: "$estimator", To: "$project")], OntologyActionConfirmation.None),
                new("unassign", "Unassign", null, [new("estimator", "Estimator", ObjectType: "estimator"), new("project", "Project", ObjectType: "estimateProject")],
                    [new(OntologyActionRuleKind.RemoveLink, LinkType: "estimatorProjects", From: "$estimator", To: "$project")], OntologyActionConfirmation.None),
            ],
            Datasources =
            [
                .. example.Datasources,
                Native("estimator", "estimatorId", "estimatorId", "name"),
                Native("assignment", "assignmentId", "assignmentId", "estimatorId", "projectCode"),
                new("rate", OntologyBackingSourceKind.External, "erp", "code", [new("code", "rateCode"), new("label", "label"), new("price.amount", "amount")], Path: "rates"),
            ]
        };
    }

    private static async Task<Guid> PublishAsync(OntologyEngineTests.DataFixture data, OntologyModel model)
    {
        var named = model with { Pack = model.Pack with { ApiName = $"P8_{Guid.NewGuid():N}"[..12] } };
        var file = JsonDocument.Parse(OntologyModelCodec.Serialize(OntologyModelCodec.ToFile(named))).RootElement;
        var imported = await data.Commands(data.Owner).ImportAsync(data.TenantId, data.Owner, new(file), default);
        Assert.True(imported.IsSuccess, imported.Error?.Message);
        var published = await data.Commands(data.Owner).PublishAsync(data.TenantId, data.Owner, imported.Value!.PackId, imported.Value.VersionId, default);
        Assert.True(published.IsSuccess, published.Error?.Message);
        var uploaded = await data.Sources(data.Editor).UploadAsync(data.TenantId, data.Editor, imported.Value.PackId, EstimatesWorkbook.FileName,
            EstimatesWorkbook.Create(), default);
        Assert.True(uploaded.IsSuccess, uploaded.Error?.Message);
        return imported.Value.PackId;
    }

    private static async Task SeedEstimatorsAsync(OntologyEngineTests.DataFixture data, Guid packId)
    {
        foreach (var (key, name) in new[] { ("E-1", "Aiko"), ("E-2", "Binh") })
            data.Db.Add(new OntologyObjectEntity
            {
                TenantId = data.TenantId,
                PackId = packId,
                ObjectType = "estimator",
                PrimaryKey = key,
                Title = name,
                Properties = JsonSerializer.SerializeToDocument(new { estimatorId = key, name })
            });
        await data.Db.SaveChangesAsync();
    }

    private static async Task<JsonElement> PropertiesAsync(OntologyEngineTests.DataFixture data, Guid packId, string type, string key)
    {
        data.Db.ChangeTracker.Clear();
        return (await data.Db.OntologyObject.AsNoTracking().SingleAsync(item => item.PackId == packId && item.ObjectType == type && item.PrimaryKey == key))
            .Properties.RootElement.Clone();
    }

    private static OntologyActionService Actions(OntologyEngineTests.DataFixture data, Guid user, TimeProvider? clock = null) => new(
        new OntologyPackRepository(data.Db), new OntologyActionRepository(data.Db), data.Objects(user), OntologyTestServices.Access(data.Db, user),
        [], new UnitOfWork(data.Db), new NoAudit(), OntologyTestServices.Notifier(data.Db), NullLogger<OntologyActionService>.Instance, clock);

    private static OntologyAutomationService Automations(OntologyEngineTests.DataFixture data, IOntologySecretProtector secrets,
        IOntologyOutboundSender sender, TimeProvider clock, IDelegatedPrincipalService? principal = null) => new(
        new OntologyAutomationRepository(data.Db), new OntologyPackRepository(data.Db), new OntologyIntegrationRepository(data.Db),
        Actions(data, Guid.Empty, clock), OntologyTestServices.Notifier(data.Db), data.Objects(Guid.Empty), OntologyTestServices.Access(data.Db, Guid.Empty),
        principal ?? new SwitchablePrincipal(), secrets, sender, NullLogger<OntologyAutomationService>.Instance, clock);

    private sealed class NoAudit : Lumora.Core.Application.Features.Audit.Interfaces.IAuditLogWriter
    {
        public Task WriteAsync(Lumora.Core.Application.Features.Audit.Contracts.AuditLogEntry entry, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class PlainSecrets : IOntologySecretProtector
    {
        public string Protect(string secret) => "p:" + secret;
        public string? Unprotect(string protectedSecret) => protectedSecret.StartsWith("p:", StringComparison.Ordinal) ? protectedSecret[2..] : null;
    }

    private sealed class SwitchablePrincipal : IDelegatedPrincipalService
    {
        public bool Allowed { get; set; } = true;
        public Task<bool> CanContinueAsync(Guid tenantId, Guid userId, IReadOnlyCollection<Guid> agentIds, CancellationToken cancellationToken) =>
            Task.FromResult(Allowed);
    }

    private sealed class ScriptedSender(int[] statuses, string body = "{}") : IOntologyOutboundSender
    {
        private int _next;
        public List<OutboundRequest> Requests { get; } = [];

        public Task<OutboundResponse> SendAsync(OutboundRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var status = _next < statuses.Length ? statuses[_next++] : 200;
            return Task.FromResult(new OutboundResponse(status, body, null));
        }
    }

    private sealed class MovableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
