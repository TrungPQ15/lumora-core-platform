using Lumora.Core.Infrastructure.Persistence;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Functions;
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

public sealed class OntologyEngineTests
{
    [Theory]
    [InlineData("540", OntologyBaseType.Decimal, false, "540")]
    [InlineData("1,250.5", OntologyBaseType.Decimal, false, "1250.5")]
    [InlineData("12", OntologyBaseType.Integer, false, "12")]
    [InlineData("46083", OntologyBaseType.Date, false, "\"2026-03-02\"")]
    [InlineData("2026-04-11", OntologyBaseType.Date, false, "\"2026-04-11\"")]
    [InlineData("yes", OntologyBaseType.Boolean, false, "true")]
    [InlineData("a; b", OntologyBaseType.String, true, "[\"a\",\"b\"]")]
    [InlineData("  Tokyo  ", OntologyBaseType.String, false, "\"Tokyo\"")]
    public void Source_values_convert_by_property_type(string raw, OntologyBaseType type, bool isArray, string expected)
    {
        Assert.True(OntologyValues.TryConvert(raw, type, isArray, out var value, out var error), error);
        Assert.Equal(expected, value!.ToJsonString());
    }

    [Theory]
    [InlineData("n/a", OntologyBaseType.Decimal)]
    [InlineData("1.5", OntologyBaseType.Integer)]
    [InlineData("3000000000", OntologyBaseType.Integer)]
    [InlineData("maybe", OntologyBaseType.Boolean)]
    [InlineData("soon", OntologyBaseType.Date)]
    [InlineData("{oops", OntologyBaseType.Json)]
    public void Values_that_do_not_fit_are_refused_with_a_reason(string raw, OntologyBaseType type)
    {
        Assert.False(OntologyValues.TryConvert(raw, type, false, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Indexing_maps_sheets_and_reports_each_rejected_row()
    {
        var sheets = Lumora.AI.Platform.Ingestion.TabularDataReader.Read(EstimatesWorkbook.Create(), EstimatesWorkbook.FileName).Value!;

        var result = OntologyIndexer.Index(OntologyLanguageTests.ExampleModel(), EstimatesWorkbook.FileName, sheets);

        Assert.Equal(3, result.Objects.Count(item => item.ObjectType == "office"));
        Assert.Equal(7, result.Objects.Count(item => item.ObjectType == "estimateProject"));
        Assert.Equal(3, result.Objects.Count(item => item.ObjectType == "estimateLine"));
        var bridge = result.Objects.Single(item => item.PrimaryKey == "P-101");
        Assert.Equal("Bridge renewal", bridge.Title);
        Assert.Equal(540m, bridge.Properties["contractValue"]!.GetValue<decimal>());
        Assert.Equal("2026-03-02", bridge.Properties["submittedOn"]!.GetValue<string>());
        Assert.Equal(4, result.ErrorCount);
        Assert.Equal([9, 10, 11, 12], result.Errors.Select(error => error.Row!.Value));
        Assert.All(result.Errors, error => Assert.Equal("Projects", error.Sheet));
        Assert.Contains("is not a number", result.Errors[0].Message);
        Assert.Contains("is not one of Draft, Submitted, Won, Lost", result.Errors[1].Message);
        Assert.Contains("duplicate primary key 'P-101'", result.Errors[2].Message);
        Assert.Contains("primary key projectCode is missing", result.Errors[3].Message);
    }

    [Fact]
    public void Missing_sheets_and_columns_are_reported_instead_of_guessed()
    {
        var sheets = Lumora.AI.Platform.Ingestion.TabularDataReader.Read(
            EstimatesWorkbook.Create(("Projects", [["Code", "Project"], ["P-1", "Only two columns"]])), EstimatesWorkbook.FileName).Value!;

        var result = OntologyIndexer.Index(OntologyLanguageTests.ExampleModel(), EstimatesWorkbook.FileName, sheets);

        Assert.Contains(result.Errors, error => error.Message.Contains("Sheet 'Offices'"));
        Assert.Contains(result.Errors, error => error.Message.Contains("Column 'Office code' for estimateProject.officeCode is missing"));
        // A missing required property still blocks nothing at parse time; the key column exists, so the row is kept.
        Assert.Equal("P-1", Assert.Single(result.Objects).PrimaryKey);
    }

    [Fact]
    public async Task Uploads_index_with_the_latest_published_version_and_replace_on_reupload()
    {
        using var data = new DataFixture();
        var early = await data.Sources(data.Editor).UploadAsync(data.TenantId, data.Editor, data.DraftPackId, EstimatesWorkbook.FileName,
            EstimatesWorkbook.Create(), default);
        Assert.Equal(OntologySourceFileStatus.Uploaded, early.Value!.Status);
        Assert.Contains("Publish a version", early.Value.Errors[0].Message);

        var uploaded = await data.Sources(data.Editor).UploadAsync(data.TenantId, data.Editor, data.PackId, EstimatesWorkbook.FileName,
            EstimatesWorkbook.Create(), default);

        Assert.True(uploaded.IsSuccess, uploaded.Error?.Message);
        Assert.Equal((OntologySourceFileStatus.Indexed, 13, 4), (uploaded.Value!.Status, uploaded.Value.ObjectCount, uploaded.Value.ErrorCount));
        var listed = (await data.Sources(data.Viewer).ListAsync(data.TenantId, data.Viewer, data.PackId, default)).Value!;
        Assert.Equal(EstimatesWorkbook.FileName, Assert.Single(listed.Expected).FileName);
        Assert.True(listed.Expected[0].Uploaded);
        Assert.Equal(7, listed.ObjectCounts["estimateProject"]);
        // A Files record at the tenant path (Phase 15), with one derived CSV per sheet beside it.
        async Task<string> SourceBlobAsync() => (await data.Db.OntologySourceFile.AsNoTracking().Include(source => source.File)
            .SingleAsync(source => source.PackId == data.PackId && source.FileName == EstimatesWorkbook.FileName)).File.BlobName;
        var original = await SourceBlobAsync();
        var folder = original[..^"original".Length];
        Assert.StartsWith($"tenants/{data.TenantId}/files/", original, StringComparison.Ordinal);
        Assert.Contains(original, data.Storage.Blobs.Keys);
        Assert.Equal(3, data.Storage.Blobs.Keys.Count(key => key.StartsWith(folder + "derived/table/", StringComparison.Ordinal)));

        // Same name, fewer rows: the objects are replaced and the old blob is removed.
        var smaller = EstimatesWorkbook.Create(("Offices", EstimatesWorkbook.Offices[..2]), ("Projects", EstimatesWorkbook.Projects[..3]), ("Lines", EstimatesWorkbook.Lines[..1]));
        var replaced = await data.Sources(data.Editor).UploadAsync(data.TenantId, data.Editor, data.PackId, EstimatesWorkbook.FileName, smaller, default);
        Assert.Equal(3, replaced.Value!.ObjectCount);
        Assert.Equal(3, await data.Db.OntologyObject.CountAsync());
        var current = await SourceBlobAsync();
        Assert.NotEqual(original, current);
        Assert.Contains(current, data.Storage.Blobs.Keys);
        Assert.DoesNotContain(data.Storage.Blobs.Keys, key => key.StartsWith(folder, StringComparison.Ordinal));

        Assert.Equal(OntologyErrors.AccessDenied,
            (await data.Sources(data.Viewer).UploadAsync(data.TenantId, data.Viewer, data.PackId, EstimatesWorkbook.FileName, smaller, default)).Error);
        Assert.Equal(ErrorTypeOf(OntologyEngineErrors.Invalid("")), (await data.Sources(data.Editor).UploadAsync(
            data.TenantId, data.Editor, data.PackId, "notes.txt", "x"u8.ToArray(), default)).Error!.Type);
        Assert.True((await data.Sources(data.Editor).DeleteAsync(data.TenantId, data.Editor, data.PackId, replaced.Value.Id, default)).IsSuccess);
        Assert.Empty(await data.Db.OntologyObject.ToArrayAsync());
        Assert.DoesNotContain(data.Storage.Blobs.Keys, key => key.StartsWith(current[..^"original".Length], StringComparison.Ordinal));
        Assert.Equal(2, await data.Db.File.CountAsync(file => file.Status == FileStatus.Deleted));
    }

    [Fact]
    public async Task Publishing_a_new_version_re_indexes_the_pack_files()
    {
        using var data = new DataFixture();
        await data.Sources(data.Editor).UploadAsync(data.TenantId, data.Editor, data.PackId, EstimatesWorkbook.FileName, EstimatesWorkbook.Create(), default);
        var commands = data.Commands(data.Owner);
        var draft = (await commands.CreateDraftAsync(data.TenantId, data.Owner, data.PackId, default)).Value!;
        // Version 2 no longer binds lines to the workbook.
        Assert.True((await commands.DeleteDefinitionAsync(data.TenantId, data.Owner, data.PackId, draft.Id, OntologyDefinitionKind.Datasource, "estimateLine", default)).IsSuccess);
        Assert.True((await commands.PublishAsync(data.TenantId, data.Owner, data.PackId, draft.Id, default)).IsSuccess);

        Assert.Equal(0, await data.Db.OntologyObject.CountAsync(item => item.ObjectType == "estimateLine"));
        Assert.Equal(10, await data.Db.OntologyObject.CountAsync());
        Assert.Equal(draft.Id, (await data.Db.OntologySourceFile.SingleAsync()).IndexedVersionId);
    }

    [Fact]
    public async Task Queries_filter_sort_aggregate_page_and_follow_links()
    {
        using var data = await DataFixture.IndexedAsync();
        var service = data.Objects(data.Viewer);
        Task<ObjectQueryResponse> Query(ObjectQueryRequest request) =>
            service.QueryAsync(data.TenantId, data.Viewer, data.PackId, request, default).ContinueWith(task => task.Result.Value!);

        var statuses = await Query(new("estimateProject", [Filter("officeCode", OntologyFilterOperator.Equals, "TK1")],
            Aggregate: new(OntologyAggregateFunction.Count, GroupBy: "status")));
        Assert.Equal([("Won", 2L), ("Lost", 1L), ("Submitted", 1L)], statuses.Aggregates!.Select(row => (row.Group!, row.Count)));

        var totals = await Query(new("estimateProject", Aggregate: new(OntologyAggregateFunction.Sum, "contractValue", "officeCode")));
        Assert.Equal([("OS1", 1490m), ("TK1", 1220m), ("CB1", 95m)], totals.Aggregates!.Select(row => (row.Group!, row.Value!.Value)));

        var largest = await Query(new("estimateProject", OrderBy: new("contractValue", true), Limit: 2, Properties: ["name", "contractValue"]));
        Assert.Equal(["P-202", "P-201"], largest.Objects.Select(row => row.PrimaryKey));
        Assert.True(largest.Truncated);
        Assert.Null(largest.NextAfter);
        Assert.Equal(["name", "contractValue"], largest.Objects[0].Properties.EnumerateObject().Select(property => property.Name));

        var firstPage = await Query(new("estimateProject", Limit: 3));
        var secondPage = await Query(new("estimateProject", Limit: 3, After: firstPage.NextAfter));
        Assert.Equal(["P-101", "P-102", "P-103"], firstPage.Objects.Select(row => row.PrimaryKey));
        Assert.Equal(["P-104", "P-201", "P-202"], secondPage.Objects.Select(row => row.PrimaryKey));

        var search = await Query(new("estimateProject", [Filter("name", OntologyFilterOperator.Contains, "ROOF"),
            Filter("contractValue", OntologyFilterOperator.LessThan, 200), Filter("submittedOn", OntologyFilterOperator.GreaterOrEqual, "2026-06-01")]));
        Assert.Equal("P-104", Assert.Single(search.Objects).PrimaryKey);
        var any = await Query(new("estimateProject", [new ObjectFilterRequest("status", OntologyFilterOperator.In, JsonSerializer.SerializeToElement(new[] { "Draft", "Submitted" }))]));
        Assert.Equal(["P-104", "P-301"], any.Objects.Select(row => row.PrimaryKey));
        var undated = await Query(new("estimateProject", [new ObjectFilterRequest("submittedOn", OntologyFilterOperator.IsNull)]));
        Assert.Equal("P-301", Assert.Single(undated.Objects).PrimaryKey);

        var projects = await Query(new("office", Traverse: new("TK1", "projects")));
        Assert.Equal("estimateProject", projects.ObjectType);
        Assert.Equal(4, projects.Objects.Count);
        var owner = await Query(new("estimateLine", Traverse: new("L3", "project")));
        Assert.Equal("P-103", Assert.Single(owner.Objects).PrimaryKey);

        var single = await service.GetAsync(data.TenantId, data.Viewer, data.PackId, "office", "OS1", default);
        Assert.Equal("Osaka office", single.Value!.Title);
        Assert.Equal(OntologyEngineErrors.ObjectNotFound, (await service.GetAsync(data.TenantId, data.Viewer, data.PackId, "office", "XX9", default)).Error);
    }

    [Fact]
    public async Task Object_security_policies_filter_rows_and_hide_properties_on_every_read_path()
    {
        using var data = await DataFixture.IndexedAsync();
        // Version 2: Tokyo projects, and projects whose office code is the caller's email, for everyone but Owners;
        // contract values only for Editors and Owners.
        var commands = data.Commands(data.Owner);
        var draft = (await commands.CreateDraftAsync(data.TenantId, data.Owner, data.PackId, default)).Value!;
        var project = OntologyLanguageTests.ExampleModel().ObjectTypes.Single(type => type.ApiName == "estimateProject") with
        {
            Security = new(
                [new("officeCode", OntologyFilterOperator.In, JsonSerializer.SerializeToElement(new[] { "TK1", OntologyCallerValues.UserEmail }))],
                [OntologyRole.Owner],
                [new(["contractValue"], [OntologyRole.Editor, OntologyRole.Owner])])
        };
        var saved = await commands.UpsertDefinitionAsync(data.TenantId, data.Owner, data.PackId, draft.Id, OntologyDefinitionKind.ObjectType,
            "estimateProject", JsonSerializer.SerializeToElement(project, OntologyJson.Options), default);
        Assert.True(saved.IsSuccess, saved.Error?.Message);
        Assert.True((await commands.PublishAsync(data.TenantId, data.Owner, data.PackId, draft.Id, default)).IsSuccess);
        var viewerEmail = (await data.Db.User.SingleAsync(user => user.Id == data.Viewer)).Email;
        var cb = await data.Db.OntologyObject.SingleAsync(item => item.PrimaryKey == "P-301");
        var properties = JsonNode.Parse(cb.Properties.RootElement.GetRawText())!.AsObject();
        properties["officeCode"] = viewerEmail;
        cb.Properties = JsonDocument.Parse(properties.ToJsonString());
        await data.Db.SaveChangesAsync();

        async Task<Lumora.Core.Application.Common.Result<ObjectQueryResponse>> Query(Guid user, ObjectQueryRequest request) =>
            await data.Objects(user).QueryAsync(data.TenantId, user, data.PackId, request, default);
        string[] Keys(ObjectQueryResponse response) => response.Objects.Select(row => row.PrimaryKey).ToArray();

        // Rows: the viewer sees Tokyo and its own project; the Owner sees all.
        var viewer = (await Query(data.Viewer, new("estimateProject"))).Value!;
        Assert.Equal(["P-101", "P-102", "P-103", "P-104", "P-301"], Keys(viewer));
        Assert.Equal(7, Keys((await Query(data.Owner, new("estimateProject"))).Value!).Length);
        // The Editor is not exempt and its email owns nothing: Tokyo only.
        Assert.Equal(["P-101", "P-102", "P-103", "P-104"], Keys((await Query(data.Editor, new("estimateProject"))).Value!));
        // Aggregates count only visible rows (in SQL, with the policy's filters).
        var byStatus = (await Query(data.Viewer, new("estimateProject", Aggregate: new(OntologyAggregateFunction.Count, GroupBy: "status")))).Value!;
        Assert.Equal(5, byStatus.Aggregates!.Sum(row => row.Count));
        // Single reads and links never reach a hidden row.
        Assert.Equal(OntologyEngineErrors.ObjectNotFound,
            (await data.Objects(data.Viewer).GetAsync(data.TenantId, data.Viewer, data.PackId, "estimateProject", "P-201", default)).Error);
        Assert.Empty((await Query(data.Viewer, new("office", Traverse: new("OS1", "projects")))).Value!.Objects);
        Assert.Equal(4, (await Query(data.Viewer, new("office", Traverse: new("TK1", "projects")))).Value!.Objects.Count);

        // Properties: hidden from the viewer, shown to an Editor.
        Assert.All(viewer.Objects, row => Assert.False(row.Properties.TryGetProperty("contractValue", out _)));
        Assert.True((await Query(data.Editor, new("estimateProject"))).Value!.Objects[0].Properties.TryGetProperty("contractValue", out _));
        // A hidden property cannot select, order, summarize or be asked for: each would reveal its values.
        foreach (var request in new ObjectQueryRequest[]
        {
            new("estimateProject", [Filter("contractValue", OntologyFilterOperator.GreaterThan, 100)]),
            new("estimateProject", OrderBy: new("contractValue", true)),
            new("estimateProject", Aggregate: new(OntologyAggregateFunction.Sum, "contractValue")),
            new("estimateProject", Aggregate: new(OntologyAggregateFunction.Count, GroupBy: "contractValue")),
            new("estimateProject", Properties: ["name", "contractValue"]),
        })
        {
            var refused = await Query(data.Viewer, request);
            Assert.Equal(Lumora.Core.Application.Errors.ErrorType.Forbidden, refused.Error!.Type);
            Assert.Contains("'contractValue' of 'estimateProject' is restricted", refused.Error.Message);
        }

        // The sources page leaves out the total of a type whose rows the caller cannot all see.
        var viewerCounts = (await data.Sources(data.Viewer).ListAsync(data.TenantId, data.Viewer, data.PackId, default)).Value!.ObjectCounts;
        var ownerCounts = (await data.Sources(data.Owner).ListAsync(data.TenantId, data.Owner, data.PackId, default)).Value!.ObjectCounts;
        Assert.False(viewerCounts.ContainsKey("estimateProject"));
        Assert.Equal(7, ownerCounts["estimateProject"]);
        Assert.True(viewerCounts.ContainsKey("office"));
    }

    [Theory]
    [InlineData("invoice", null, "is not an object type of this pack. Types: estimateLine, estimateNote, estimateProject, office")]
    [InlineData("office", "budget", "'budget' is not a property of 'office'. Properties: officeCode, name, region")]
    [InlineData("estimateProject", "contractValue:contains", "Contains does not apply to 'contractValue'")]
    [InlineData("estimateProject", "contractValue:eq:cheap", "is not a valid Number value for 'contractValue'")]
    [InlineData("estimateProject", "status:in:Won", "In needs a list")]
    [InlineData("office", "link:offices", "'offices' is not a link of 'office'. Links: projects")]
    public async Task Invalid_queries_explain_what_the_pack_offers(string objectType, string? problem, string expected)
    {
        using var data = await DataFixture.IndexedAsync();
        var parts = problem?.Split(':') ?? [];
        var request = parts switch
        {
            ["link", var link] => new ObjectQueryRequest(objectType, Traverse: new("TK1", link)),
            [var property] => new ObjectQueryRequest(objectType, OrderBy: new(property)),
            [var property, "contains"] => new ObjectQueryRequest(objectType, [Filter(property, OntologyFilterOperator.Contains, "1")]),
            [var property, "eq", var value] => new ObjectQueryRequest(objectType, [Filter(property, OntologyFilterOperator.Equals, value)]),
            [var property, "in", var value] => new ObjectQueryRequest(objectType, [Filter(property, OntologyFilterOperator.In, value)]),
            _ => new ObjectQueryRequest(objectType)
        };

        var result = await data.Objects(data.Viewer).QueryAsync(data.TenantId, data.Viewer, data.PackId, request, default);

        Assert.Contains(expected, result.Error!.Message);
    }

    [Fact]
    public async Task Object_data_needs_workspace_access_even_when_an_agent_offers_the_schema()
    {
        using var data = await DataFixture.IndexedAsync();
        var scope = await data.ScopeAsync();

        var outsider = await data.Objects(data.Outsider).QueryInScopeAsync(scope, data.Outsider, new("office"), 50, default);
        var viewer = await data.Objects(data.Viewer).QueryInScopeAsync(scope, data.Viewer, new("office"), 50, default);

        Assert.Equal(OntologyEngineErrors.DataAccessDenied, outsider.Error);
        Assert.Equal(3, viewer.Value!.Objects.Count);
        Assert.Equal(OntologyErrors.PackNotFound,
            (await data.Objects(data.Outsider).QueryAsync(data.TenantId, data.Outsider, data.PackId, new("office"), default)).Error);
    }

    [Fact]
    public async Task Large_source_files_are_queued_and_indexed_by_the_background_worker()
    {
        using var data = new DataFixture();
        // The workbook plus an unused, incompressible part: above the inline size, and still a valid workbook.
        using var buffer = new MemoryStream();
        buffer.Write(EstimatesWorkbook.Create());
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Update, leaveOpen: true))
        {
            var padding = new byte[OntologySourceService.InlineIndexBytes + 200_000];
            Random.Shared.NextBytes(padding);
            using var entry = zip.CreateEntry("xl/media/padding.bin", System.IO.Compression.CompressionLevel.NoCompression).Open();
            entry.Write(padding);
        }
        var large = buffer.ToArray();
        Assert.True(large.LongLength > OntologySourceService.InlineIndexBytes);
        var sources = data.Sources(data.Editor);

        var uploaded = await sources.UploadAsync(data.TenantId, data.Editor, data.PackId, EstimatesWorkbook.FileName, large, default);

        Assert.True(uploaded.IsSuccess, uploaded.Error?.Message);
        Assert.Equal(OntologySourceFileStatus.Queued, uploaded.Value!.Status);
        Assert.False(await data.Db.OntologyObject.AnyAsync());
        Assert.True(await data.Sources(Guid.Empty).IndexNextQueuedAsync(default));
        data.Db.ChangeTracker.Clear();
        var file = await data.Db.OntologySourceFile.AsNoTracking().SingleAsync();
        Assert.Equal(OntologySourceFileStatus.Indexed, file.Status);
        Assert.True(file.ObjectCount > 0);
        Assert.True(await data.Db.OntologyObject.AnyAsync(item => item.ObjectType == "estimateProject"));
        Assert.False(await data.Sources(Guid.Empty).IndexNextQueuedAsync(default));

        // A run that stalled (its worker stopped) is claimed again after the lease.
        var stalled = await data.Db.OntologySourceFile.SingleAsync();
        stalled.Status = OntologySourceFileStatus.Indexing;
        stalled.UpdatedAt = DateTime.UtcNow - OntologySourceService.IndexingLease - TimeSpan.FromMinutes(1);
        await data.Db.SaveChangesAsync();
        Assert.True(await data.Sources(Guid.Empty).IndexNextQueuedAsync(default));
        data.Db.ChangeTracker.Clear();
        Assert.Equal(OntologySourceFileStatus.Indexed, (await data.Db.OntologySourceFile.AsNoTracking().SingleAsync()).Status);
    }

    [Fact]
    public async Task Many_to_many_links_are_followed_through_their_join_type_both_ways()
    {
        using var data = await DataFixture.IndexedAsync();
        var example = OntologyLanguageTests.ExampleModel();
        var estimator = new ObjectTypeDefinition("estimator", "Estimator", null, null, "estimatorId", "name",
            [new("estimatorId", "Estimator ID", BaseType: OntologyBaseType.String, IsRequired: true), new("name", "Name", BaseType: OntologyBaseType.String)]);
        var assignment = new ObjectTypeDefinition("assignment", "Assignment", null, null, "assignmentId", "assignmentId",
            [new("assignmentId", "Assignment ID", BaseType: OntologyBaseType.String, IsRequired: true),
             new("estimatorId", "Estimator", BaseType: OntologyBaseType.String), new("projectCode", "Project", BaseType: OntologyBaseType.String)]);
        DatasourceBindingDefinition Native(string type, string key, params string[] fields) =>
            new(type, OntologyBackingSourceKind.Native, type, key, fields.Select(field => new PropertyMappingDefinition(field, field)).ToArray());
        var link = new LinkTypeDefinition("estimatorProjects", null, OntologyLinkCardinality.ManyToMany,
            new("estimator", "projects", "Projects"), new("estimateProject", "estimators", "Estimators"),
            Through: new("assignment", "estimatorId", "projectCode"));
        var model = example with
        {
            ObjectTypes = [.. example.ObjectTypes, estimator, assignment],
            LinkTypes = [.. example.LinkTypes, link],
            Datasources = [.. example.Datasources, Native("estimator", "estimatorId", "estimatorId", "name"),
                Native("assignment", "assignmentId", "assignmentId", "estimatorId", "projectCode")]
        };
        Assert.DoesNotContain(OntologyModelValidator.Validate(model, OntologyLanguageTests.Implementations), issue => issue.Severity == OntologyIssueSeverity.Error);
        Assert.Contains(OntologyModelValidator.Validate(model with
        {
            LinkTypes = [.. example.LinkTypes, link with { Through = new("assignment", "estimatorId", "missing") }]
        }, OntologyLanguageTests.Implementations), issue => issue.Path == "linkTypes.estimatorProjects.through.targetKeyProperty");

        OntologyObjectEntity Row(string type, string key, object properties) => new()
        {
            TenantId = data.TenantId,
            PackId = data.PackId,
            ObjectType = type,
            PrimaryKey = key,
            Title = key,
            Properties = JsonSerializer.SerializeToDocument(properties)
        };
        data.Db.AddRange(
            Row("estimator", "E-1", new { estimatorId = "E-1", name = "Aiko" }),
            Row("estimator", "E-2", new { estimatorId = "E-2", name = "Binh" }),
            Row("assignment", "A-1", new { assignmentId = "A-1", estimatorId = "E-1", projectCode = "P-101" }),
            Row("assignment", "A-2", new { assignmentId = "A-2", estimatorId = "E-1", projectCode = "P-301" }),
            Row("assignment", "A-3", new { assignmentId = "A-3", estimatorId = "E-2", projectCode = "P-301" }));
        await data.Db.SaveChangesAsync();
        var scope = (await data.ScopeAsync()) with { Model = model };
        async Task<string[]> Follow(string type, string key, string linkName, int limit = 50)
        {
            var result = await data.Objects(data.Viewer).QueryInScopeAsync(scope, data.Viewer,
                new(type, OrderBy: new(type == "estimator" ? "projectCode" : "estimatorId"), Traverse: new(key, linkName)), limit, default);
            Assert.True(result.IsSuccess, result.Error?.Message);
            return result.Value!.Objects.Select(row => row.PrimaryKey).ToArray();
        }

        Assert.Equal(["P-101", "P-301"], await Follow("estimator", "E-1", "projects"));
        Assert.Equal(["E-1", "E-2"], await Follow("estimateProject", "P-301", "estimators"));
        Assert.Empty(await Follow("estimateProject", "P-104", "estimators"));
        Assert.Contains("estimator.projects → estimateProject (ManyToMany; inverse estimateProject.estimators; through assignment)",
            OntologyPackContext.Compose(model, 1));
    }

    [Fact]
    public async Task System_filters_pushed_into_the_query_keep_every_row_the_evaluator_keeps()
    {
        using var data = new DataFixture();
        var agentId = Guid.NewGuid();
        var day = new DateTime(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc);
        var threads = Enumerable.Range(0, 12).Select(index => new AgentChatSessionEntity
        {
            TenantId = data.TenantId,
            UserId = data.Viewer,
            AgentId = index % 2 == 0 ? agentId : Guid.NewGuid(),
            Title = index % 3 == 0 ? "Kestrel review" : $"Thread {index}",
            Status = index % 4 == 0 ? AgentChatSessionStatus.Archived : AgentChatSessionStatus.Active,
            CreatedAt = day.AddHours(index * 7),
            UpdatedAt = day.AddHours(index * 7 + 1)
        }).ToList();
        data.Db.AddRange(threads);
        await data.Db.SaveChangesAsync();
        var source = new ThreadsSystemSource(data.Db);
        static OntologySystemFilter F(string field, OntologyFilterOperator op, params string[] values) => new(field, op, values);
        var cases = new OntologySystemFilter[][]
        {
            [F("title", OntologyFilterOperator.Equals, "Kestrel review")],
            [F("agentId", OntologyFilterOperator.In, agentId.ToString(), "not-a-guid")],
            [F("id", OntologyFilterOperator.Equals, threads[3].Id.ToString().ToUpperInvariant())],
            [F("status", OntologyFilterOperator.In, "Archived")],
            [F("status", OntologyFilterOperator.Equals, "archived")],
            [F("updatedAt", OntologyFilterOperator.GreaterOrEqual, "2026-11-11")],
            [F("updatedAt", OntologyFilterOperator.LessThan, "2026-11-11T12:00:00Z")],
            [F("createdAt", OntologyFilterOperator.Equals, "2026-11-11")],
            [F("title", OntologyFilterOperator.Contains, "kestrel"), F("status", OntologyFilterOperator.NotEquals, "Archived")]
        };
        var all = await source.ReadAsync(data.TenantId, data.Viewer, [], 100, default);
        Assert.Equal(12, all.Count);
        foreach (var filters in cases)
        {
            var query = new OntologyObjectQuery(data.TenantId, data.PackId, "thread",
                filters.Select(filter => new OntologyObjectFilter(filter.Field, filter.Operator,
                    filter.Field.EndsWith("At", StringComparison.Ordinal) ? OntologyValueKind.Date : OntologyValueKind.Text, filter.Values)).ToArray(),
                null, 100, null);
            string[] Kept(IReadOnlyList<OntologySystemRow> rows) => OntologyObjectEvaluator.Apply(rows,
                row => JsonSerializer.SerializeToElement(row.Fields), row => row.Key, query).Select(row => row.Key).Order().ToArray();
            var pushed = await source.ReadAsync(data.TenantId, data.Viewer, filters, 100, default);
            // Same answer after the evaluator, from fewer rows read.
            Assert.Equal(Kept(all), Kept(pushed));
            Assert.True(pushed.Count <= all.Count);
        }
        Assert.Equal(4, (await source.ReadAsync(data.TenantId, data.Viewer, cases[0], 100, default)).Count);
        Assert.Empty(await source.ReadAsync(data.TenantId, data.Viewer, cases[4], 100, default));
    }

    [Fact]
    public async Task System_sources_return_only_what_the_caller_may_see()
    {
        using var data = new DataFixture();
        data.Db.AddRange(
            new AgentEntity { TenantId = data.TenantId, Name = "Public helper", Visibility = AgentVisibility.Public, CreatedByUserId = data.Owner, Status = AgentStatus.Ready },
            new AgentEntity { TenantId = data.TenantId, Name = "Mine", Visibility = AgentVisibility.Private, CreatedByUserId = data.Viewer, Status = AgentStatus.Ready },
            new AgentEntity { TenantId = data.TenantId, Name = "Someone else's", Visibility = AgentVisibility.Private, CreatedByUserId = data.Owner, Status = AgentStatus.Ready },
            new AgentEntity { TenantId = Guid.NewGuid(), Name = "Other tenant", Visibility = AgentVisibility.Public, CreatedByUserId = data.Owner, Status = AgentStatus.Ready });
        await data.Db.SaveChangesAsync();
        var model = OntologyLanguageTests.ExampleModel() with
        {
            ObjectTypes = [new ObjectTypeDefinition("assistant", "Assistant", null, null, "agentId", "name",
                [new("agentId", "Agent ID", BaseType: OntologyBaseType.String, IsRequired: true), new("name", "Name", BaseType: OntologyBaseType.String),
                 new("visibility", "Visibility", BaseType: OntologyBaseType.String)])],
            LinkTypes = [],
            ActionTypes = [],
            Functions = [],
            Datasources = [new DatasourceBindingDefinition("assistant", OntologyBackingSourceKind.System, "agents", "id",
                [new("id", "agentId"), new("name", "name"), new("visibility", "visibility")])]
        };
        Assert.DoesNotContain(OntologyModelValidator.Validate(model, OntologyLanguageTests.Implementations), issue => issue.Severity == OntologyIssueSeverity.Error);
        var badField = model with { Datasources = [model.Datasources[0] with { Mappings = [new("id", "agentId"), new("secret", "name")] }] };
        Assert.Contains(OntologyModelValidator.Validate(badField, OntologyLanguageTests.Implementations),
            issue => issue.Path == "datasources.assistant.mappings.name.sourceField");
        var scope = new OntologyObjectScope(data.TenantId, data.PackId, Guid.NewGuid(), model);

        // An outsider to the pack still reads System data under the agents feature's own rules.
        var result = await data.Objects(data.Outsider).QueryInScopeAsync(scope, data.Viewer,
            new("assistant", OrderBy: new("name")), 50, default);

        Assert.Equal(["Mine", "Public helper"], result.Value!.Objects.Select(row => row.Title));
        Assert.Equal(OntologyBackingSourceKind.System, result.Value.Source);
    }

    [Fact]
    public async Task Objects_query_is_offered_with_a_bound_pack_and_cites_each_object()
    {
        using var data = await DataFixture.IndexedAsync();
        var scope = await data.ScopeAsync();
        var function = new ObjectsQueryFunction(data.Objects(data.Viewer));
        var citations = new OntologyCitationScope();
        OntologyFunctionContext Context(Guid user, OntologyObjectScope? objectScope) =>
            new(data.TenantId, user, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), citations, null, objectScope);

        Assert.False(await function.IsAvailableAsync(Context(data.Viewer, null), default));
        Assert.True(await function.IsAvailableAsync(Context(data.Viewer, scope), default));
        var arguments = JsonDocument.Parse("""
            {"objectType":"estimateProject","filters":[{"property":"officeCode","operator":"eq","value":"TK1"},
             {"property":"status","operator":"in","value":["Won","Lost"]}],"orderBy":{"property":"contractValue","descending":true}}
            """).RootElement;
        Assert.True(OntologyArgumentValidator.TryValidate(function.ParameterSchema, arguments.GetRawText(), out _, out var schemaError), schemaError);

        var result = await function.ExecuteAsync(Context(data.Viewer, scope), arguments, default);

        Assert.True(result.Succeeded, result.ModelContent);
        Assert.StartsWith("[S1] Estimate project P-101 · Bridge renewal:", result.ModelContent);
        Assert.Contains("[S3] Estimate project P-103 · Tunnel repair:", result.ModelContent);
        Assert.Equal("estimateProject, officeCode eq \"TK1\", status in [\"Won\",\"Lost\"]", function.SummarizeInput(arguments));
        var cited = citations.Citations[0];
        Assert.Equal((OntologyCitationKinds.Object, "estimateProject", "P-101", data.PackId), (cited.Kind, cited.ObjectType, cited.ObjectKey, cited.PackId));
        // With several ontologies, an object is cited in the one its type comes from, not in the agent's first (Phase 25).
        var second = scope with { PackId = Guid.NewGuid(), TypePacks = new Dictionary<string, Guid> { ["estimateProject"] = data.PackId } };
        var elsewhere = new OntologyCitationScope();
        await function.ExecuteAsync(new(data.TenantId, data.Viewer, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), elsewhere, null, second),
            arguments, default);
        Assert.NotEmpty(elsewhere.Citations);
        Assert.All(elsewhere.Citations, citation => Assert.Equal(data.PackId, citation.PackId));
        // The same object keeps its marker in later queries of the run.
        await function.ExecuteAsync(Context(data.Viewer, scope), JsonDocument.Parse("""{"objectType":"estimateProject","filters":[{"property":"projectCode","operator":"eq","value":"P-101"}]}""").RootElement, default);
        Assert.Equal(3, citations.Citations.Count);

        var aggregate = await function.ExecuteAsync(Context(data.Viewer, scope), JsonDocument.Parse(
            """{"objectType":"estimateProject","aggregate":{"function":"count","groupBy":"status"},"limit":1}""").RootElement, default);
        Assert.StartsWith("Aggregate of estimateProject:\n- Won: count 3", aggregate.ModelContent);
        Assert.DoesNotContain("objects match", aggregate.ModelContent, StringComparison.Ordinal);
        var nothing = await function.ExecuteAsync(Context(data.Viewer, scope), JsonDocument.Parse(
            """{"objectType":"estimateProject","filters":[{"property":"projectCode","operator":"eq","value":"none"}]}""").RootElement, default);
        Assert.StartsWith("No estimateProject objects match.", nothing.ModelContent);
        Assert.Contains("it has no labels", nothing.ModelContent, StringComparison.Ordinal);

        var denied = await new ObjectsQueryFunction(data.Objects(data.Outsider)).ExecuteAsync(Context(data.Outsider, scope),
            JsonDocument.Parse("""{"objectType":"office"}""").RootElement, default);
        Assert.Equal(OntologyFunctionErrorCodes.AccessDenied, denied.ErrorCode);
        Assert.Contains("do not have access to this pack's data", denied.ModelContent);
    }

    [Fact]
    public void The_schema_validator_checks_nested_arguments()
    {
        var schema = new ObjectsQueryFunction(null!).ParameterSchema;
        bool Valid(string json, out string error) => OntologyArgumentValidator.TryValidate(schema, json, out _, out error);

        Assert.False(Valid("""{"objectType":"office","filters":[{"property":"name","operator":"like"}]}""", out var operatorError));
        Assert.Contains("'filters[0].operator' must be one of", operatorError);
        Assert.False(Valid("""{"objectType":"office","orderBy":{"property":"name","by":"x"}}""", out var extraError));
        Assert.Contains("'orderBy.by' is not a supported argument", extraError);
        Assert.False(Valid("""{"objectType":"office","limit":500}""", out var limitError));
        Assert.Contains("'limit' must be at most 50", limitError);
        Assert.False(Valid("""{"objectType":"office","traverse":{"link":"projects"}}""", out var requiredError));
        Assert.Contains("'traverse.fromPrimaryKey' is required", requiredError);
    }

    private static ObjectFilterRequest Filter(string property, OntologyFilterOperator op, object value) =>
        new(property, op, JsonSerializer.SerializeToElement(value));

    private static Lumora.Core.Application.Errors.ErrorType ErrorTypeOf(Lumora.Core.Application.Common.AppError error) => error.Type;

    // The Phase 3 fixture plus a published example pack, a draft-only pack, sources and objects.
    internal sealed class DataFixture : IDisposable
    {
        private readonly OntologyServiceTests.Fixture _inner = new();
        public MemoryBlobStorage Storage { get; } = new();
        public CoreTestDbContext Db => _inner.Db;
        public Guid TenantId => _inner.TenantId;
        public Guid Owner => _inner.Owner;
        public Guid Editor => _inner.Editor;
        public Guid Viewer => _inner.Viewer;
        public Guid Outsider => _inner.Outsider;
        public Guid PackId { get; }
        public Guid DraftPackId { get; }

        public DataFixture()
        {
            PackId = _inner.PublishExampleAsync().GetAwaiter().GetResult();
            var draftFile = JsonDocument.Parse(OntologyLanguageTests.ExampleFile().GetRawText()
                .Replace("\"Estimates_Demo\"", "\"Ontology_draft\"", StringComparison.Ordinal)).RootElement;
            DraftPackId = _inner.Commands(Editor).ImportAsync(TenantId, Editor, new(draftFile), default).GetAwaiter().GetResult().Value!.PackId;
        }

        public static async Task<DataFixture> IndexedAsync()
        {
            var fixture = new DataFixture();
            var result = await fixture.Sources(fixture.Editor).UploadAsync(fixture.TenantId, fixture.Editor, fixture.PackId,
                EstimatesWorkbook.FileName, EstimatesWorkbook.Create(), default);
            Assert.True(result.IsSuccess, result.Error?.Message);
            return fixture;
        }

        public OntologySourceService Sources(Guid user, params string[] permissions) => new(
            new OntologyPackRepository(_inner.Db), new OntologySourceFileRepository(_inner.Db), new OntologyObjectRepository(_inner.Db),
            OntologyTestServices.Access(_inner.Db, user, permissions), Storage, new OntologyActionRepository(_inner.Db),
            TestFiles.Service(_inner.Db, Storage),
            OntologyTestServices.Callers(_inner.Db, OntologyTestServices.Access(_inner.Db, user, permissions)),
            NullLogger<OntologySourceService>.Instance);

        public OntologyObjectService Objects(Guid user, params string[] permissions)
        {
            var currentUser = OntologyTestServices.CurrentUser(user, permissions);
            return new(new OntologyPackRepository(_inner.Db), new OntologyObjectRepository(_inner.Db),
                OntologyTestServices.Access(_inner.Db, user, permissions),
                [new AgentsSystemSource(_inner.Db, currentUser), new ThreadsSystemSource(_inner.Db)],
                OntologyTestServices.Callers(_inner.Db, OntologyTestServices.Access(_inner.Db, user, permissions)));
        }

        public OntologyPackCommandService Commands(Guid user) => new(new OntologyPackRepository(_inner.Db),
            OntologyTestServices.Access(_inner.Db, user, Permissions.Ontology.Create), new OntologyServiceTests.FunctionCatalog(),
            new NullAudit(), NullLogger<OntologyPackCommandService>.Instance, Sources(user));

        public async Task<OntologyObjectScope> ScopeAsync()
        {
            var repository = new OntologyPackRepository(_inner.Db);
            var version = (await repository.GetLatestPublishedAsync(TenantId, PackId, default))!;
            return new(TenantId, PackId, version.Id, OntologyModelCodec.FromVersion(version.Pack, version));
        }

        public void Dispose() => _inner.Dispose();
    }

    internal sealed class MemoryBlobStorage : IPrivateBlobStorageService
    {
        public Dictionary<string, byte[]> Blobs { get; } = [];

        public async Task<BlobUploadResult> UploadAsync(Stream content, string blobName, string contentType, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            if (!Blobs.TryAdd(blobName, buffer.ToArray())) throw new InvalidOperationException("The blob already exists.");
            return new BlobUploadResult("private", blobName, buffer.Length);
        }

        public Task<Stream> DownloadAsync(string containerName, string blobName, CancellationToken cancellationToken) =>
            Task.FromResult<Stream>(new MemoryStream(Blobs[blobName]));

        public Task DeleteIfExistsAsync(string blobName, CancellationToken cancellationToken)
        {
            Blobs.Remove(blobName);
            return Task.CompletedTask;
        }

        public Task SetTagsAsync(string blobName, IReadOnlyDictionary<string, string> tags, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class NullAudit : Lumora.Core.Application.Features.Audit.Interfaces.IAuditLogWriter
    {
        public Task WriteAsync(Lumora.Core.Application.Features.Audit.Contracts.AuditLogEntry entry, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
