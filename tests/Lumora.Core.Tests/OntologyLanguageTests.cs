using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Application.Features.Ontology.Language;
using Engine = Lumora.Core.Application.Features.Ontology.Engine;
using Lumora.Core.Domain.Enums;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class OntologyLanguageTests
{
    internal static readonly IReadOnlySet<string> Implementations =
        new HashSet<string>(StringComparer.Ordinal) { "knowledge.search", "files.analyze" };

    // The documented example pack; tests keep it valid.
    internal static string ExamplePath(string name)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "docs", "ontology", "examples", name);
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException(name);
    }

    internal static JsonElement ExampleFile(string name = "estimates-demo.ontology.json") =>
        JsonDocument.Parse(File.ReadAllText(ExamplePath(name))).RootElement.Clone();

    internal static OntologyModel ExampleModel()
    {
        var model = OntologyModelCodec.FromFile(ExampleFile(), null, out var error);
        Assert.Null(error);
        return model!;
    }

    private static OntologyModel With(Func<JsonObject, JsonObject> change)
    {
        var node = JsonNode.Parse(ExampleFile().GetRawText())!.AsObject();
        var element = JsonDocument.Parse(change(node).ToJsonString()).RootElement.Clone();
        var model = OntologyModelCodec.FromFile(element, null, out var error);
        Assert.Null(error);
        return model!;
    }

    private static IReadOnlyList<OntologyIssue> Errors(OntologyModel model) =>
        OntologyModelValidator.Validate(model, Implementations).Where(issue => issue.Severity == OntologyIssueSeverity.Error).ToArray();

    [Fact]
    public void The_documented_example_pack_is_valid()
    {
        var model = ExampleModel();

        Assert.Empty(Errors(model));
        Assert.Equal(4, model.ObjectTypes.Count);
        Assert.Equal(3, model.LinkTypes.Count);
        Assert.Equal(3, model.ActionTypes.Count);
        Assert.Contains("Director Sato", model.OperationalSpec);
    }

    [Theory]
    [InlineData("pack", "apiName", "2026 pack", OntologyIssueCodes.InvalidName, "pack.apiName")]
    [InlineData("objectTypes.0", "primaryKeyProperty", "missing", OntologyIssueCodes.UnknownReference, "objectTypes.office.primaryKeyProperty")]
    [InlineData("objectTypes.0", "titleProperty", "missing", OntologyIssueCodes.UnknownReference, "objectTypes.office.titleProperty")]
    [InlineData("objectTypes.0.properties.0", "valueType", "postalCode", OntologyIssueCodes.UnknownReference, "objectTypes.office.properties.officeCode.valueType")]
    [InlineData("objectTypes.0.properties.0", "isRequired", "false", OntologyIssueCodes.InvalidKey, "objectTypes.office.primaryKeyProperty")]
    [InlineData("linkTypes.0.source", "apiName", "name", OntologyIssueCodes.NameConflict, "linkTypes.officeProjects.source.apiName")]
    [InlineData("linkTypes.0.target", "objectType", "invoice", OntologyIssueCodes.UnknownReference, "linkTypes.officeProjects.target.objectType")]
    [InlineData("functions.0", "implementationKey", "web.search", OntologyIssueCodes.UnknownImplementation, "functions.estimates.search_documents.implementationKey")]
    [InlineData("datasources.0.mappings.0", "property", "code", OntologyIssueCodes.UnknownReference, "datasources.office.mappings.code.property")]
    [InlineData("datasources.0", "primaryKeyField", "Office", OntologyIssueCodes.InvalidKey, "datasources.office.primaryKeyField")]
    [InlineData("datasources.0", "kind", "System", OntologyIssueCodes.UnknownSystemSource, "datasources.office.source")]
    [InlineData("valueTypes.2.constraints", "pattern", "[unclosed", OntologyIssueCodes.InvalidConstraint, "valueTypes.officeCode.constraints.pattern")]
    [InlineData("actionTypes.0.rules.0.values", "status", "$missing", OntologyIssueCodes.UnknownReference, "actionTypes.submitEstimate.rules[0].values.status")]
    [InlineData("objectTypes.1", "writebackEnabled", "false", OntologyIssueCodes.NotWritable, "actionTypes.submitEstimate.rules[0].objectType")]
    [InlineData("actionTypes.0.rules.0", "kind", "DeleteObject", OntologyIssueCodes.NotWritable, "actionTypes.submitEstimate.rules[0].kind")]
    // Function-backed rules run since Phase 8; one without a function is incomplete.
    [InlineData("actionTypes.0.rules.0", "kind", "CallFunction", OntologyIssueCodes.Required, "actionTypes.submitEstimate.rules[0].function")]
    [InlineData("actionTypes.0.rules.0", "object", "$nobody", OntologyIssueCodes.UnknownReference, "actionTypes.submitEstimate.rules[0].object")]
    [InlineData("actionTypes.0.rules.0.values", "projectCode", "P-1", OntologyIssueCodes.InvalidKey, "actionTypes.submitEstimate.rules[0].values.projectCode")]
    [InlineData("actionTypes.0.rules.0.values", "status", "Pending", OntologyIssueCodes.InvalidConstraint, "actionTypes.submitEstimate.rules[0].values.status")]
    [InlineData("actionTypes.0.rules.0.values", "submittedOn", "someday", OntologyIssueCodes.InvalidType, "actionTypes.submitEstimate.rules[0].values.submittedOn")]
    [InlineData("actionTypes.0.submissionCriteria.0", "parameter", "project.color", OntologyIssueCodes.UnknownReference, "actionTypes.submitEstimate.submissionCriteria.project.color")]
    public void Invalid_definitions_are_reported_with_a_code_and_path(
        string container, string field, string value, string code, string path)
    {
        var model = With(root =>
        {
            JsonNode target = root;
            foreach (var part in container.Split('.'))
                target = int.TryParse(part, out var index) ? target[index]! : target[part]!;
            target.AsObject()[field] = value is "true" or "false" ? JsonValue.Create(value == "true") : JsonValue.Create(value);
            return root;
        });

        Assert.Contains(Errors(model), issue => issue.Code == code && issue.Path == path);
    }

    [Fact]
    public void System_types_accept_only_the_edits_a_registered_writer_supports()
    {
        var model = ExampleModel();
        var thread = new ObjectTypeDefinition("thread", "Thread", null, null, "threadId", "title",
            [new("threadId", "Thread", BaseType: OntologyBaseType.String, IsRequired: true), new("title", "Title", BaseType: OntologyBaseType.String),
             new("agentId", "Agent", BaseType: OntologyBaseType.String)], WritebackEnabled: true);
        DatasourceBindingDefinition Binding(string source) => new("thread", OntologyBackingSourceKind.System, source, "id",
            [new("id", "threadId"), new("title", "title"), new("agentId", "agentId")]);
        ActionTypeDefinition Rename(string property) => new("renameThread", "Rename thread", null,
            [new("thread", "Thread", ObjectType: "thread"), new("title", "Title", BaseType: OntologyBaseType.String)],
            [new(OntologyActionRuleKind.ModifyObject, "thread", Values: new Dictionary<string, string> { [property] = "$title" })]);
        OntologyModel With(DatasourceBindingDefinition binding, ActionTypeDefinition action) => model with
        {
            ObjectTypes = [.. model.ObjectTypes, thread],
            Datasources = [.. model.Datasources, binding],
            ActionTypes = [action]
        };

        Assert.DoesNotContain(Errors(With(Binding("threads"), Rename("title"))), issue => issue.Path.StartsWith("actionTypes", StringComparison.Ordinal));
        Assert.Contains(Errors(With(Binding("threads"), Rename("agentId"))), issue => issue.Code == OntologyIssueCodes.NotWritable);
        Assert.Contains(Errors(With(Binding("agents") with { Mappings = [new("id", "threadId"), new("name", "title")] }, Rename("title"))),
            issue => issue.Code == OntologyIssueCodes.NotWritable && issue.Message.Contains("threads", StringComparison.Ordinal));
    }

    [Fact]
    public void Link_rules_edit_the_foreign_key_and_need_both_ends()
    {
        var model = ExampleModel();
        var move = new ActionTypeDefinition("moveNote", "Move note", null,
            [new("note", "Note", ObjectType: "estimateNote"), new("project", "Project", ObjectType: "estimateProject")],
            [new(OntologyActionRuleKind.AddLink, LinkType: "projectNotes", From: "$project", To: "$note")]);
        var wrongSide = move with { Rules = [move.Rules[0] with { From = "$note", To = "$project" }] };
        var fileLink = move with { Rules = [new(OntologyActionRuleKind.AddLink, LinkType: "officeProjects", From: "$project", To: "$note")] };

        Assert.DoesNotContain(Errors(model with { ActionTypes = [move] }), issue => issue.Path.StartsWith("actionTypes", StringComparison.Ordinal));
        Assert.Contains(Errors(model with { ActionTypes = [wrongSide] }), issue => issue.Path == "actionTypes.moveNote.rules[0].from");
        // officeProjects sets estimateProject.officeCode, which is writable; its ends must still match the link.
        Assert.Contains(Errors(model with { ActionTypes = [fileLink] }), issue => issue.Path == "actionTypes.moveNote.rules[0].to");
    }

    private const string ProjectPolicy = """
        { "rows": [ { "property": "status", "operator": "NotEquals", "value": "Cancelled" },
                    { "property": "officeCode", "operator": "In", "value": [ "TKY", "$user.id" ] } ],
          "allRowsRoles": [ "Owner" ],
          "restrictedProperties": [ { "properties": [ "contractValue" ], "visibleTo": [ "Editor", "Owner" ] } ] }
        """;

    private static OntologyModel WithProjectPolicy(string policy) => With(file =>
    {
        var project = file["objectTypes"]!.AsArray().Single(item => (string?)item!["apiName"] == "estimateProject")!.AsObject();
        project["security"] = JsonNode.Parse(policy);
        return file;
    });

    [Fact]
    public void An_object_security_policy_is_valid_and_survives_export_and_import()
    {
        var model = WithProjectPolicy(ProjectPolicy);

        Assert.Empty(Errors(model));
        var exported = OntologyModelCodec.Serialize(OntologyModelCodec.ToFile(model));
        var imported = OntologyModelCodec.FromFile(JsonDocument.Parse(exported).RootElement, null, out var error);
        Assert.Null(error);
        var security = imported!.ObjectTypes.Single(item => item.ApiName == "estimateProject").Security!;
        Assert.Equal(2, security.Rows!.Count);
        Assert.Equal(["TKY", "$user.id"], security.Rows[1].Value!.Value.EnumerateArray().Select(item => item.GetString()));
        Assert.Equal([OntologyRole.Owner], security.AllRowsRoles);
        Assert.Equal([OntologyRole.Editor, OntologyRole.Owner], Assert.Single(security.RestrictedProperties!).VisibleTo);
        // The policy is part of the version's content.
        Assert.Equal(OntologyModelCodec.ContentHash(model), OntologyModelCodec.ContentHash(imported));
        Assert.NotEqual(OntologyModelCodec.ContentHash(ExampleModel()), OntologyModelCodec.ContentHash(model));
    }

    [Theory]
    [InlineData("""{ "rows": [ { "property": "owner", "operator": "Equals", "value": "$user.id" } ] }""",
        "UnknownReference", "security.rows[0].property")]
    [InlineData("""{ "rows": [ { "property": "name", "operator": "Equals", "value": "$user.groups" } ] }""",
        "InvalidConstraint", "security.rows[0].value")]
    [InlineData("""{ "rows": [ { "property": "contractValue", "operator": "Equals", "value": "$user.id" } ] }""",
        "InvalidConstraint", "security.rows[0]")]
    [InlineData("""{ "rows": [ { "property": "name", "operator": "GreaterThan", "value": "$user.email" } ] }""",
        "InvalidConstraint", "security.rows[0]")]
    [InlineData("""{ "rows": [ { "property": "contractValue", "operator": "GreaterThan", "value": "large" } ] }""",
        "InvalidConstraint", "security.rows[0]")]
    [InlineData("""{ "rows": [ { "property": "status", "operator": "Equals" } ] }""",
        "InvalidConstraint", "security.rows[0]")]
    [InlineData("""{ "restrictedProperties": [ { "properties": [ "projectCode" ], "visibleTo": [ "Owner" ] } ] }""",
        "InvalidKey", "security.restrictedProperties[0].properties")]
    [InlineData("""{ "restrictedProperties": [ { "properties": [ "contractValue" ], "visibleTo": [] } ] }""",
        "Required", "security.restrictedProperties[0].visibleTo")]
    [InlineData("""{ "restrictedProperties": [ { "properties": [ "contractValue" ], "visibleTo": [ "Owner" ] }, { "properties": [ "contractValue" ], "visibleTo": [ "Editor" ] } ] }""",
        "Duplicate", "security.restrictedProperties.contractValue")]
    public void Invalid_object_security_policies_are_reported_with_their_path(string policy, string code, string path)
    {
        var errors = Errors(WithProjectPolicy(policy));

        Assert.Contains(errors, issue => issue.Code == code && issue.Path == $"objectTypes.estimateProject.{path}");
    }

    [Fact]
    public void A_policy_becomes_filters_for_the_caller_and_hides_restricted_properties_by_role()
    {
        var model = WithProjectPolicy("""
            { "rows": [ { "property": "officeCode", "operator": "In", "value": [ "TKY", "$user.id" ] },
                        { "property": "name", "operator": "Equals", "value": "$user.email" } ],
              "allRowsRoles": [ "Owner" ],
              "restrictedProperties": [ { "properties": [ "contractValue" ], "visibleTo": [ "Editor", "Owner" ] } ] }
            """);
        var type = model.ObjectTypes.Single(item => item.ApiName == "estimateProject");
        var kinds = Engine.OntologyValues.KindsOf(type, model);
        var userId = Guid.NewGuid();
        Engine.OntologyCaller Caller(OntologyRole? role, string? email = "a@b.test") =>
            new(userId, email, role);

        var viewer = Engine.OntologyObjectSecurity.RowFilters(type, kinds, Caller(OntologyRole.Viewer)).Value!;
        Assert.Equal(["TKY", userId.ToString()], viewer[0].Values);
        Assert.Equal(["a@b.test"], viewer[1].Values);
        Assert.Empty(Engine.OntologyObjectSecurity.RowFilters(type, kinds, Caller(OntologyRole.Owner)).Value!);
        // Without an email the condition can hold for no object.
        var noEmail = Assert.Single(Engine.OntologyObjectSecurity.RowFilters(type, kinds, Caller(OntologyRole.Viewer, null)).Value!);
        Assert.Equal(("projectCode", Lumora.Core.Domain.Interfaces.OntologyFilterOperator.IsNull), (noEmail.Property, noEmail.Operator));

        Assert.Equal(["contractValue"], Engine.OntologyObjectSecurity.HiddenProperties(type, Caller(OntologyRole.Viewer)));
        Assert.Equal(["contractValue"], Engine.OntologyObjectSecurity.HiddenProperties(type, Caller(null)));
        Assert.Empty(Engine.OntologyObjectSecurity.HiddenProperties(type, Caller(OntologyRole.Editor)));
        // Types without a policy add nothing.
        var office = model.ObjectTypes.Single(item => item.ApiName == "office");
        Assert.Empty(Engine.OntologyObjectSecurity.RowFilters(office, kinds, Caller(null)).Value!);
    }

    [Fact]
    public void Policy_roles_must_be_workspace_roles()
    {
        var file = JsonNode.Parse(ExampleFile().GetRawText())!.AsObject();
        file["objectTypes"]![1]!.AsObject()["security"] = JsonNode.Parse("""{ "allRowsRoles": [ "Admin" ] }""");

        Assert.Null(OntologyModelCodec.FromFile(Parse(file), null, out var error));
        Assert.Contains("$.objectTypes[1].security.allRowsRoles", error);
    }

    [Fact]
    public void Duplicates_and_limits_are_structural_errors()
    {
        var model = ExampleModel();
        var duplicate = model with { ObjectTypes = [.. model.ObjectTypes, model.ObjectTypes[0]] };
        var tooLong = model with { OperationalSpec = new string('x', OntologyLimits.MaxOperationalSpecLength + 1) };

        Assert.Contains(OntologyModelValidator.ValidateStructure(duplicate),
            issue => issue.Code == OntologyIssueCodes.Duplicate && issue.Path == "objectTypes.office");
        Assert.Contains(OntologyModelValidator.ValidateStructure(tooLong),
            issue => issue.Code == OntologyIssueCodes.TooLong && issue.Path == "operationalSpec");
        // References are not structural: an unknown implementation key does not block storing a draft.
        var unknownImplementation = model with { Functions = [model.Functions[0] with { ImplementationKey = "web.search" }] };
        Assert.DoesNotContain(OntologyModelValidator.ValidateStructure(unknownImplementation), issue => issue.Severity == OntologyIssueSeverity.Error);
    }

    [Fact]
    public void Types_without_a_datasource_get_a_warning_that_does_not_block()
    {
        // Without bindings nothing is writable, so the example's actions are left out here.
        var model = ExampleModel() with { Datasources = [], ActionTypes = [] };

        var issues = OntologyModelValidator.Validate(model, Implementations);

        Assert.DoesNotContain(issues, issue => issue.Severity == OntologyIssueSeverity.Error);
        Assert.Equal(4, issues.Count(issue => issue.Code == OntologyIssueCodes.MissingDatasource));
    }

    [Fact]
    public void Import_files_are_strict_about_format_and_unknown_fields()
    {
        var unknown = JsonNode.Parse(ExampleFile().GetRawText())!.AsObject();
        unknown["objectTypes"]![0]!.AsObject()["primaryKey"] = "officeCode";
        var wrongFormat = JsonNode.Parse(ExampleFile().GetRawText())!.AsObject();
        wrongFormat["format"] = "palantir/v2";
        var badEnum = JsonNode.Parse(ExampleFile().GetRawText())!.AsObject();
        badEnum["valueTypes"]![0]!.AsObject()["baseType"] = "Money";

        Assert.Null(OntologyModelCodec.FromFile(Parse(unknown), null, out var unknownError));
        Assert.Contains("$.objectTypes[0].primaryKey", unknownError);
        Assert.Null(OntologyModelCodec.FromFile(Parse(wrongFormat), null, out var formatError));
        Assert.Contains("lumora.ontology/v1", formatError);
        Assert.Null(OntologyModelCodec.FromFile(Parse(badEnum), null, out var enumError));
        Assert.Contains("$.valueTypes[0].baseType", enumError);
    }

    [Fact]
    public void A_mapping_file_replaces_the_binding_of_the_same_object_type()
    {
        var model = OntologyModelCodec.FromFile(ExampleFile(), ExampleFile("estimates-demo.mapping.json"), out var error);

        Assert.Null(error);
        Assert.Equal(4, model!.Datasources.Count);
        var office = Assert.Single(model.Datasources, binding => binding.ObjectType == "office");
        Assert.Equal("offices_master.csv", office.Source);
        Assert.Empty(Errors(model));
    }

    [Fact]
    public void Export_is_canonical_so_the_content_hash_is_stable()
    {
        var model = ExampleModel();
        var reordered = model with { ObjectTypes = model.ObjectTypes.Reverse().ToArray(), Functions = model.Functions.Reverse().ToArray() };

        var exported = OntologyModelCodec.Serialize(OntologyModelCodec.ToFile(model));
        var roundTrip = OntologyModelCodec.FromFile(JsonDocument.Parse(exported).RootElement, null, out var error);

        Assert.Null(error);
        Assert.Equal(OntologyModelCodec.ContentHash(model), OntologyModelCodec.ContentHash(reordered));
        Assert.Equal(OntologyModelCodec.ContentHash(model), OntologyModelCodec.ContentHash(roundTrip!));
        Assert.Equal(64, OntologyModelCodec.ContentHash(model).Length);
        Assert.NotEqual(OntologyModelCodec.ContentHash(model),
            OntologyModelCodec.ContentHash(model with { OperationalSpec = "changed" }));
    }

    [Fact]
    public void The_runtime_context_summarizes_definitions_and_includes_the_spec()
    {
        var text = OntologyPackContext.Compose(ExampleModel(), 3);

        Assert.StartsWith("## LumoraOntology pack", text);
        Assert.Contains("Estimates_Demo \"Estimate management\", version 3", text);
        Assert.Contains("- estimateProject (Estimate project)", text);
        Assert.Contains("status (estimateStatus: String, required)", text);
        Assert.Contains("- office.projects → estimateProject (OneToMany; inverse estimateProject.office)", text);
        Assert.Contains("- estimateStatus: String, one of Draft, Submitted, Won, Lost", text);
        Assert.Contains("### Action types (proposed with actions.propose; a person confirms before anything changes)", text);
        Assert.Contains("- markWon (Mark estimate as won; a workspace owner approves)", text);
        Assert.Contains("Parameters: project: estimateProject key. Requires project.status Equals Draft.", text);
        Assert.Contains("### Operational spec (reference data)", text);
        Assert.Contains("Director Sato", text);
        // Prominent types come first.
        Assert.True(text.IndexOf("- estimateProject", StringComparison.Ordinal) < text.IndexOf("- estimateLine", StringComparison.Ordinal));
    }

    [Fact]
    public void The_runtime_context_is_bounded_and_skips_hidden_items()
    {
        var model = ExampleModel();
        var many = Enumerable.Range(0, 120).Select(index => model.ObjectTypes[0] with
        {
            ApiName = $"type{index}",
            Description = new string('d', 500)
        }).ToArray();
        var hidden = model.ObjectTypes[2] with { Visibility = OntologyVisibility.Hidden };
        var bounded = OntologyPackContext.Compose(model with
        {
            ObjectTypes = [.. many, hidden],
            OperationalSpec = new string('s', OntologyPackContext.MaxSpecLength + 500)
        }, 1);

        Assert.Contains(OntologyPackContext.SummaryTruncated, bounded);
        Assert.Contains(OntologyPackContext.SpecTruncated, bounded);
        Assert.True(bounded.Length < OntologyPackContext.MaxSummaryLength + OntologyPackContext.MaxSpecLength + 200);
        Assert.DoesNotContain("- estimateLine", bounded);
    }

    private static JsonElement Parse(JsonNode node) => JsonDocument.Parse(node.ToJsonString()).RootElement.Clone();
}
