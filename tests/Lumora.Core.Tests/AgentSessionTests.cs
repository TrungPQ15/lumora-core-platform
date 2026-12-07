using Xunit;
using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Runtime;
using Lumora.Core.Application.Features.Agents.Sessions;
using Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Tests;

// Phase 16, P1: agent inputs, pre-computed variables, object scope and objects.query fromVariable.
public sealed class AgentSessionTests
{
    private static readonly Guid PackId = Guid.NewGuid();
    private static OntologyObjectScope Scope(OntologyModel? model = null) =>
        new(Guid.NewGuid(), PackId, Guid.NewGuid(), model ?? OntologyLanguageTests.ExampleModel());
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
    private static Dictionary<string, JsonElement> Values(params (string Name, object Value)[] values) =>
        values.ToDictionary(item => item.Name, item => Json(item.Value), StringComparer.Ordinal);

    private static readonly AgentSessionSetup OfficeSetup = new(
        Inputs:
        [
            new("office", "Office code", AgentInputType.Text, Required: true),
            new("status", "Project status")
        ],
        Variables:
        [
            new("officeRow", ObjectType: "office", Filters: [new("officeCode", OntologyFilterOperator.Equals, Json("$input.office"))]),
            new("projects", FromVariable: "officeRow", Link: "projects", Limit: 10, Hidden: true),
            new("open", ObjectType: "estimateProject",
                Filters: [new("status", OntologyFilterOperator.Equals, Json("$input.status"))], Limit: 5)
        ],
        InitialMessage: "Review the office's estimates.");

    [Fact]
    public void Setup_rules_accept_a_valid_setup_and_reject_broken_references()
    {
        Assert.Null(AgentSessionSetupRules.Check(OfficeSetup));
        Assert.Null(AgentSessionSetupRules.Check(null));
        Assert.Contains("defined twice", AgentSessionSetupRules.Check(new([new("a", "A"), new("a", "A again")])));
        Assert.Contains("earlier variable", AgentSessionSetupRules.Check(new(Variables: [new("next", FromVariable: "later", Link: "projects")])));
        Assert.Contains("unknown input", AgentSessionSetupRules.Check(new(Variables:
            [new("x", ObjectType: "office", Filters: [new("officeCode", OntologyFilterOperator.Equals, Json("$input.missing"))])])));
        Assert.Contains("needs a value", AgentSessionSetupRules.Check(new(Variables:
            [new("x", ObjectType: "office", Filters: [new("officeCode", OntologyFilterOperator.Equals)])])));
        Assert.Contains("must name its object type", AgentSessionSetupRules.Check(new([new("o", "Office", AgentInputType.Object)])));
        Assert.Contains("1 to 50", AgentSessionSetupRules.Check(new(Variables: [new("x", ObjectType: "office", Limit: 51)])));
        Assert.Contains("used twice", AgentSessionSetupRules.Check(new([new("office", "Office")], [new("office", ObjectType: "office")])));
    }

    [Fact]
    public void Inputs_are_required_typed_and_normalized()
    {
        var preparer = new AgentSessionPreparer(new FakeObjects());
        var setup = new AgentSessionSetup(
        [
            new("code", "Code", Required: true), new("count", "Count", AgentInputType.Number),
            new("due", "Due date", AgentInputType.Date), new("urgent", "Urgent", AgentInputType.Boolean)
        ]);

        var missing = preparer.CheckInputs(setup, Values());
        Assert.Equal(AgentChatErrors.InvalidSessionInputs("SESSION_INPUT_REQUIRED", "Enter Code.", ("label", "Code")), missing.Error);
        // A session from before the agent had inputs is not asked for them.
        Assert.True(preparer.CheckInputs(setup, Values(), enforceRequired: false).IsSuccess);

        var ok = preparer.CheckInputs(setup, Values(("code", "  TK1\nnext "), ("count", "12.5"), ("due", "2026-11-20"), ("urgent", "true")));
        Assert.True(ok.IsSuccess);
        Assert.Equal("TK1 next", ok.Value!["code"].GetString());
        Assert.Equal(12.5m, ok.Value["count"].GetDecimal());
        Assert.True(ok.Value["urgent"].GetBoolean());

        Assert.False(preparer.CheckInputs(setup, Values(("code", "x"), ("due", "20/11/2026"))).IsSuccess);
        Assert.False(preparer.CheckInputs(setup, Values(("code", "x"), ("count", "many"))).IsSuccess);
        Assert.False(preparer.CheckInputs(setup, Values(("code", "x"), ("other", "y"))).IsSuccess);
        Assert.False(preparer.CheckInputs(setup, Values(("code", new string('x', 201)))).IsSuccess);
    }

    [Fact]
    public async Task Variables_run_in_order_fill_placeholders_and_list_the_rest_as_cited_prepared_data()
    {
        var objects = new FakeObjects();
        objects.Rows["office"] = [Row("TK1", "Tokyo 1", new { officeCode = "TK1", name = "Tokyo 1", region = "Kanto" })];
        objects.Linked[("TK1", "projects")] = [Row("P-1", "Bridge", new { projectCode = "P-1", status = "Open" }),
            Row("P-2", "Tunnel", new { projectCode = "P-2", status = "Won" })];
        objects.Rows["estimateProject"] = [Row("P-1", "Bridge", new { projectCode = "P-1", status = "Open" })];
        var preparer = new AgentSessionPreparer(objects);
        var citations = new OntologyCitationScope();
        var inputs = preparer.CheckInputs(OfficeSetup, Values(("office", "TK1"))).Value!;

        var prepared = await preparer.PrepareAsync(OfficeSetup, inputs, "Help the team of office {{input.office}}.\n{{var.officeRow}}",
            Scope(), Guid.NewGuid(), citations, default);

        Assert.StartsWith("Help the team of office \"TK1\".\n### officeRow (1 Office objects)", prepared.Instructions);
        Assert.Contains("[S1] Office TK1 · Tokyo 1:", prepared.Instructions);
        // The hidden link step is read but not shown; the status filter was skipped because its optional input is absent.
        var projects = prepared.Variables.Single(item => item.Name == "projects");
        Assert.Equal(["P-1", "P-2"], projects.Objects.Select(row => row.PrimaryKey));
        Assert.Equal("estimateProject", projects.ObjectType);
        Assert.DoesNotContain("### projects", prepared.SessionSection);
        Assert.Contains("- Office code (office): \"TK1\"", prepared.SessionSection);
        Assert.Contains("- Project status (status): (not given)", prepared.SessionSection);
        Assert.Contains("### open (1 Estimate project objects)", prepared.SessionSection);
        Assert.Contains("Filter on 'status' skipped", Assert.Single(prepared.Variables.Single(item => item.Name == "open").Notes!));
        Assert.Empty(objects.Requests.Single(request => request.ObjectType == "estimateProject" && request.Traverse is null).Filters!);
        var officeFilter = Assert.Single(objects.Requests.First().Filters!);
        Assert.Equal("TK1", officeFilter.Value!.Value.GetString());
        Assert.Equal(2, citations.Citations.Count);
    }

    [Fact]
    public async Task A_variable_that_cannot_run_reports_a_safe_error_and_later_link_steps_stop()
    {
        var objects = new FakeObjects { Failure = OntologyEngineErrors.DataAccessDenied };
        var preparer = new AgentSessionPreparer(objects);
        var prepared = await preparer.PrepareAsync(OfficeSetup, Values(("office", "TK1")), null, Scope(), Guid.NewGuid(),
            new OntologyCitationScope(), default);

        Assert.Equal("you may not read these objects", prepared.Variables[0].Error);
        Assert.Contains("which has no objects", prepared.Variables[1].Error);
        Assert.Contains("### officeRow: unavailable (you may not read these objects)", prepared.SessionSection);

        var withoutPack = await preparer.PrepareAsync(OfficeSetup, Values(("office", "TK1")), null, null, Guid.NewGuid(),
            new OntologyCitationScope(), default);
        Assert.All(withoutPack.Variables, variable => Assert.Contains("no ontology", variable.Error));
    }

    [Fact]
    public void Object_scope_keeps_listed_types_hides_other_properties_and_drops_links_to_removed_types()
    {
        var model = OntologyLanguageTests.ExampleModel();
        var narrowed = AgentObjectScopeNarrowing.Apply(model,
            [new("office"), new("estimateProject", ["status"])]);

        Assert.Equal(["office", "estimateProject"], narrowed.ObjectTypes.Select(type => type.ApiName));
        var project = narrowed.ObjectTypes.Single(type => type.ApiName == "estimateProject");
        // The primary key and title stay; contract values and dates are hidden from every role.
        Assert.Equal(["projectCode", "name", "status"], project.Properties.Select(property => property.ApiName));
        var hidden = project.Security!.RestrictedProperties!.Last();
        Assert.Empty(hidden.VisibleTo);
        Assert.Contains("contractValue", hidden.Properties);
        Assert.Equal(["officeProjects"], narrowed.LinkTypes.Select(link => link.ApiName));
        Assert.Same(model, AgentObjectScopeNarrowing.Apply(model, null));
    }

    [Fact]
    public async Task Objects_query_can_start_from_a_prepared_variable()
    {
        var objects = new FakeObjects();
        objects.Rows["estimateProject"] = [Row("P-1", "Bridge", new { projectCode = "P-1" })];
        var function = new ObjectsQueryFunction(objects);
        var context = new OntologyFunctionContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            new OntologyCitationScope(), ObjectScope: Scope(),
            ObjectSets: [new OntologyObjectSet("projects", "estimateProject", ["P-1", "P-2"]), new("none", "office", [])]);

        var result = await function.ExecuteAsync(context, Json(new { objectType = "estimateProject", fromVariable = "projects" }), default);
        Assert.True(result.Succeeded);
        var keyFilter = Assert.Single(objects.Requests.Single().Filters!);
        Assert.Equal(("projectCode", OntologyFilterOperator.In), (keyFilter.Property, keyFilter.Operator));
        Assert.Equal(["P-1", "P-2"], keyFilter.Value!.Value.EnumerateArray().Select(item => item.GetString()));

        Assert.Contains("no prepared variable", (await function.ExecuteAsync(context, Json(new { objectType = "office", fromVariable = "x" }), default)).ModelContent);
        Assert.Contains("holds estimateProject objects", (await function.ExecuteAsync(context, Json(new { objectType = "office", fromVariable = "projects" }), default)).ModelContent);
        Assert.Contains("has no office objects", (await function.ExecuteAsync(context, Json(new { objectType = "office", fromVariable = "none" }), default)).ModelContent);
        Assert.Single(objects.Requests);
    }

    [Fact]
    public void Setup_round_trips_as_json_and_an_empty_setup_is_stored_as_none()
    {
        var stored = AgentSessionSetupJson.Write(OfficeSetup)!;
        var read = AgentSessionSetupJson.Read(stored)!;
        Assert.Equal("Review the office's estimates.", read.InitialMessage);
        Assert.Equal(AgentInputType.Text, read.InputList[0].Type);
        Assert.Equal(OntologyFilterOperator.Equals, read.VariableList[0].Filters![0].Operator);
        Assert.Contains("\"operator\":\"Equals\"", stored.RootElement.GetRawText());
        Assert.Null(AgentSessionSetupJson.Write(new AgentSessionSetup()));
        Assert.Null(AgentSessionSetupJson.Read(JsonDocument.Parse("\"not an object\"")));
    }

    private static ObjectRowResponse Row(string key, string title, object properties) => new(key, title, Json(properties));

    private sealed class FakeObjects : IOntologyObjectService
    {
        public Dictionary<string, ObjectRowResponse[]> Rows { get; } = [];
        public Dictionary<(string Key, string Link), ObjectRowResponse[]> Linked { get; } = [];
        public List<ObjectQueryRequest> Requests { get; } = [];
        public AppError? Failure { get; init; }

        public Task<Result<ObjectQueryResponse>> QueryInScopeAsync(OntologyObjectScope scope, Guid userId, ObjectQueryRequest request,
            int maxLimit, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (Failure is not null) return Task.FromResult(Result<ObjectQueryResponse>.Failure(Failure));
            if (request.Traverse is { } traverse)
            {
                var target = scope.Model.LinkTypes.Single(link => link.Source.ApiName == traverse.Link).Target.ObjectType;
                return Task.FromResult(Result<ObjectQueryResponse>.Success(new(target, OntologyBackingSourceKind.File,
                    Linked.GetValueOrDefault((traverse.FromPrimaryKey, traverse.Link), []), null, false, null)));
            }
            return Task.FromResult(Result<ObjectQueryResponse>.Success(new(request.ObjectType, OntologyBackingSourceKind.File,
                Rows.GetValueOrDefault(request.ObjectType, []), null, false, null)));
        }

        public Task<Result<ObjectQueryResponse>> QueryAsync(Guid tenantId, Guid userId, Guid packId, ObjectQueryRequest request,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Result<ObjectRowResponse>> GetAsync(Guid tenantId, Guid userId, Guid packId, string objectType, string primaryKey,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<OntologySnapshotMask?> SnapshotMaskAsync(Guid tenantId, Guid userId, OntologyPackEntity pack,
            IReadOnlyCollection<(string Type, string Key)> snapshotObjects, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
