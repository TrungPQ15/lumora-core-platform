using System.Text;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Files;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace Lumora.Core.Tests;

/// <summary>Phase 12: ontologies from an uploaded OWL/Turtle model and an R2RML mapping.</summary>
public sealed class Phase12Tests(ITestOutputHelper output)
{
    internal static readonly OntologyPackHeader Pack = new("Sales", "Sales");

    internal const string Model = """
        @prefix owl: <http://www.w3.org/2002/07/owl#> .
        @prefix rdfs: <http://www.w3.org/2000/01/rdf-schema#> .
        @prefix xsd: <http://www.w3.org/2001/XMLSchema#> .
        @prefix skos: <http://www.w3.org/2004/02/skos/core#> .
        @prefix ex: <https://example.test/sales/> .
        <https://example.test/sales/ontology> a owl:Ontology ; rdfs:label "Sales Planning"@en ; owl:versionInfo "0.1" .
        ex:StrategicAccount a owl:Class ; rdfs:label "Strategic Account"@en, "{vi}"@vi ; rdfs:comment "A group."@en .
        ex:Customer a owl:Class ; rdfs:label "Customer"@en .
        <https://example.test/sales/StrategicAccount/account_name> a owl:DatatypeProperty ; rdfs:domain ex:StrategicAccount ;
          rdfs:range xsd:string ; rdfs:label "account_name"@en .
        <https://example.test/sales/StrategicAccount/plan_amount> a owl:DatatypeProperty ; rdfs:domain ex:StrategicAccount ;
          rdfs:range xsd:decimal ; rdfs:label "plan_amount"@en ; ex:unit "USD" ; ex:source "Salesforce" .
        <https://example.test/sales/StrategicAccount/signed_tcv_ytd> a owl:DatatypeProperty ; rdfs:domain ex:StrategicAccount ;
          rdfs:range xsd:decimal ; rdfs:label "signed_tcv_ytd"@en .
        <https://example.test/sales/Customer/customer_id> a owl:DatatypeProperty ; rdfs:domain ex:Customer ; rdfs:range xsd:integer ; rdfs:label "customer_id"@en .
        <https://example.test/sales/Customer/customer_name> a owl:DatatypeProperty ; rdfs:domain ex:Customer ; rdfs:range xsd:string ; rdfs:label "customer_name"@en .
        <https://example.test/sales/Customer/status> a owl:DatatypeProperty ; rdfs:domain ex:Customer ; rdfs:range xsd:string ; rdfs:label "status"@en ;
          ex:hasCodeList <https://example.test/sales/codeList/CustomerStatus> .
        <https://example.test/sales/Customer/strategic_account> a owl:ObjectProperty ; rdfs:domain ex:Customer ; rdfs:range ex:StrategicAccount ; rdfs:label "strategic_account"@en .
        <https://example.test/sales/Customer/parent_customer> a owl:ObjectProperty ; rdfs:domain ex:Customer ; rdfs:range ex:Customer ; rdfs:label "parent_customer"@en .
        <https://example.test/sales/codeList/CustomerStatus> a skos:ConceptScheme ; skos:prefLabel "Customer status"@en .
        <https://example.test/sales/codeList/CustomerStatus/A> a skos:Concept ; skos:inScheme <https://example.test/sales/codeList/CustomerStatus> ; skos:notation "ACTIVE" .
        <https://example.test/sales/codeList/CustomerStatus/I> a skos:Concept ; skos:inScheme <https://example.test/sales/codeList/CustomerStatus> ; skos:notation "INACTIVE" .
        """;

    internal const string Mapping = """"
        @prefix rr: <http://www.w3.org/ns/r2rml#> .
        @prefix xsd: <http://www.w3.org/2001/XMLSchema#> .
        <urn:map:StrategicAccount> a rr:TriplesMap ;
          rr:logicalTable [ rr:sqlQuery """SELECT g.id AS group_id, g.name AS account_name, g.plan AS plan_amount FROM sales.customer_group g""" ] ;
          rr:subjectMap [ rr:template "https://example.test/sales/strategicaccount/{group_id}" ; rr:class <https://example.test/sales/StrategicAccount> ] ;
          rr:predicateObjectMap [ rr:predicate <https://example.test/sales/StrategicAccount/account_name> ; rr:objectMap [ rr:column "account_name" ] ] ;
          rr:predicateObjectMap [ rr:predicate <https://example.test/sales/StrategicAccount/plan_amount> ; rr:objectMap [ rr:column "plan_amount" ; rr:datatype xsd:decimal ] ] .
        <urn:map:MetricSignedTcvYtd> a rr:TriplesMap ;
          rr:logicalTable [ rr:sqlQuery """SELECT v.group_id AS group_id, v.tcv AS signed_tcv_ytd FROM sales.metrics v""" ] ;
          rr:subjectMap [ rr:template "https://example.test/sales/strategicaccount/{group_id}" ] ;
          rr:predicateObjectMap [ rr:predicate <https://example.test/sales/StrategicAccount/signed_tcv_ytd> ; rr:objectMap [ rr:column "signed_tcv_ytd" ] ] .
        <urn:map:Customer> a rr:TriplesMap ;
          rr:logicalTable [ rr:tableName "sales.customer" ] ;
          rr:subjectMap [ rr:template "https://example.test/sales/customer/{customer_id}" ; rr:class <https://example.test/sales/Customer> ] ;
          rr:predicateObjectMap [ rr:predicate <https://example.test/sales/Customer/customer_id> ; rr:objectMap [ rr:column "customer_id" ] ] ;
          rr:predicateObjectMap [ rr:predicate <https://example.test/sales/Customer/customer_name> ; rr:objectMap [ rr:column "customer_name" ] ] ;
          rr:predicateObjectMap [ rr:predicate <https://example.test/sales/Customer/strategic_account> ;
            rr:objectMap [ rr:template "https://example.test/sales/strategicaccount/{customer_group_id}" ; rr:termType rr:IRI ] ] ;
          rr:predicateObjectMap [ rr:predicate <https://example.test/sales/Customer/parent_customer> ;
            rr:objectMap [ rr:template "https://example.test/sales/customer/{parent_customer_id}" ; rr:termType rr:IRI ] ] .
        """";

    [Fact]
    public void A_turtle_model_becomes_object_types_properties_links_and_code_lists()
    {
        // The Vietnamese label as the sample files carry it: UTF-8 bytes read as Latin-1 ("TÃ\u00A0i khoáº£n…").
        var garbled = System.Text.Encoding.Latin1.GetString(System.Text.Encoding.UTF8.GetBytes("Tài khoản chiến lược"));
        var result = OntologyTurtleConverter.Convert(Model.Replace("{vi}", garbled, StringComparison.Ordinal), null, Pack);
        Assert.Null(result.Error);
        var model = result.Model!;
        var account = Assert.Single(model.ObjectTypes, type => type.ApiName == "StrategicAccount");
        Assert.Equal("Strategic Account", account.DisplayName);
        Assert.Equal("Tài khoản chiến lược", account.Labels!["vi"]);
        // The sample files also lost the 0xA0 byte of "à" to a plain space; it is restored.
        var spaced = OntologyTurtleConverter.Convert(Model.Replace("{vi}", garbled.Replace("\u00A0", " ", StringComparison.Ordinal), StringComparison.Ordinal), null, Pack);
        Assert.Equal("Tài khoản chiến lược", spaced.Model!.ObjectTypes.Single(type => type.ApiName == "StrategicAccount").Labels!["vi"]);
        Assert.Equal(["Sales Planning"], account.Groups);
        var plan = Assert.Single(account.Properties, property => property.ApiName == "plan_amount");
        Assert.Equal(("plan_amount", OntologyBaseType.Decimal, "USD", "Salesforce"), (plan.DisplayName, plan.BaseType!.Value, plan.Unit, plan.SourceSystem));
        // Without a mapping the key is a hidden property; the title is the first name property.
        Assert.Equal("object_id", account.PrimaryKeyProperty);
        Assert.Equal("account_name", account.TitleProperty);
        var customer = Assert.Single(model.ObjectTypes, type => type.ApiName == "Customer");
        Assert.Equal("customer_id", customer.PrimaryKeyProperty);
        Assert.Equal("CustomerStatus", Assert.Single(customer.Properties, property => property.ApiName == "status").ValueType);
        Assert.Equal(["ACTIVE", "INACTIVE"], Assert.Single(model.ValueTypes).Constraints!.AllowedValues);
        var link = Assert.Single(model.LinkTypes, link => link.ApiName == "Customer_strategic_account");
        Assert.Equal(("StrategicAccount", "customers", "Customer", "strategic_account"),
            (link.Source.ObjectType, link.Source.ApiName, link.Target.ObjectType, link.Target.ApiName));
        Assert.Null(link.ForeignKeyProperty);
        var self = Assert.Single(model.LinkTypes, link => link.ApiName == "Customer_parent_customer");
        Assert.NotEqual(self.Source.ApiName, self.Target.ApiName);
        Assert.Equal((2, 6, 2, 1, 0, 1), (result.Report!.ObjectTypes, result.Report.Properties, result.Report.LinkTypes,
            result.Report.ValueTypes, result.Report.BoundObjectTypes, result.Report.RepairedTexts));
        Assert.DoesNotContain(OntologyModelValidator.Validate(model, new HashSet<string>()), issue => issue.Severity == OntologyIssueSeverity.Error);
    }

    [Fact]
    public void The_mapping_can_name_the_title_property()
    {
        // No title hint: the first visible text property (2026-12-07: no guessing from words in API names).
        var plain = OntologyTurtleConverter.Convert(Model.Replace("{vi}", "x", StringComparison.Ordinal), Mapping, Pack).Model!;
        Assert.Equal("customer_name", plain.ObjectTypes.Single(item => item.ApiName == "Customer").TitleProperty);

        var titled = Mapping.Replace("""<urn:map:Customer> a rr:TriplesMap ;""",
            """<urn:map:Customer> a rr:TriplesMap ; <https://lumora.app/ns/mapping#title> "status" ;""", StringComparison.Ordinal);
        var model = OntologyTurtleConverter.Convert(Model.Replace("{vi}", "x", StringComparison.Ordinal), titled, Pack).Model!;
        Assert.Equal("status", model.ObjectTypes.Single(item => item.ApiName == "Customer").TitleProperty);
    }

    [Fact]
    public void An_r2rml_mapping_adds_sql_sources_keys_backing_columns_and_foreign_keys()
    {
        var result = OntologyTurtleConverter.Convert(Model.Replace("{vi}", "x", StringComparison.Ordinal), Mapping, Pack);
        Assert.Null(result.Error);
        var model = result.Model!;
        var account = model.Datasources.Single(binding => binding.ObjectType == "StrategicAccount");
        Assert.Equal(OntologyBackingSourceKind.Sql, account.Kind);
        Assert.Equal(["StrategicAccount", "MetricSignedTcvYtd"], account.SqlSources!.Select(source => source.Name));
        Assert.Equal("group_id", account.PrimaryKeyField);
        Assert.Contains(account.Mappings, mapping => mapping is { Property: "signed_tcv_ytd", SourceField: "signed_tcv_ytd", SourceName: "MetricSignedTcvYtd" });
        var type = model.ObjectTypes.Single(item => item.ApiName == "StrategicAccount");
        Assert.Equal("group_id", type.PrimaryKeyProperty);
        Assert.Equal(OntologyVisibility.Hidden, type.Properties.Single(p => p.ApiName == "group_id").Visibility);
        var customer = model.Datasources.Single(binding => binding.ObjectType == "Customer");
        Assert.Equal("SELECT * FROM sales.customer", Assert.Single(customer.SqlSources!).Query);
        Assert.Equal("customer_group_id", model.LinkTypes.Single(link => link.ApiName == "Customer_strategic_account").ForeignKeyProperty);
        Assert.Equal("parent_customer_id", model.LinkTypes.Single(link => link.ApiName == "Customer_parent_customer").ForeignKeyProperty);
        Assert.Equal(2, result.Report!.BoundObjectTypes);
        var errors = OntologyModelValidator.Validate(model, new HashSet<string>()).Where(issue => issue.Severity == OntologyIssueSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(issue => $"{issue.Path}: {issue.Message}")));
    }

    [Fact]
    public void Invalid_turtle_names_the_file_and_line()
    {
        Assert.Contains("ontology file is not valid Turtle (line 1)", OntologyTurtleConverter.Convert("ex:a ex:b ex:c .", null, Pack).Error);
        Assert.Contains("mapping file", OntologyTurtleConverter.Convert(Model, "<urn:a> <urn:b> \"x", Pack).Error);
        Assert.Contains("no owl:Class", OntologyTurtleConverter.Convert("<urn:a> <urn:b> <urn:c> .", null, Pack).Error);
    }

    [Fact]
    public async Task Uploading_the_model_and_mapping_rebuilds_the_draft_and_keeps_policies_edited_in_lumora()
    {
        using var fixture = new OntologyServiceTests.Fixture();
        var pack = (await fixture.Commands(fixture.Editor).CreateAsync(fixture.TenantId, fixture.Editor,
            new CreateOntologyPackRequest("Sales", "Sales"), default)).Value!;
        var store = new MemoryFiles();
        OntologyModelFileService Service(Guid user) => new(new OntologyPackRepository(fixture.Db),
            OntologyTestServices.Access(fixture.Db, user), new OntologyServiceTests.FunctionCatalog(), store, new NoAudit(),
            NullLogger<OntologyModelFileService>.Instance);
        var model = Encoding.UTF8.GetBytes(Model.Replace("{vi}", "x", StringComparison.Ordinal));
        var mapping = Encoding.UTF8.GetBytes(Mapping);
        async Task<OntologyModel> Draft(Guid versionId)
        {
            var version = (await new OntologyPackRepository(fixture.Db).GetVersionAsync(fixture.TenantId, pack.Id, versionId, true, default))!;
            return OntologyModelCodec.FromVersion(version.Pack, version);
        }

        var early = await Service(fixture.Editor).UploadAsync(fixture.TenantId, fixture.Editor, pack.Id, OntologyModelFileKind.Mapping, "m.r2rml.ttl", mapping, default);
        Assert.Contains("before its mapping", early.Error!.Message);
        Assert.False((await Service(fixture.Viewer).UploadAsync(fixture.TenantId, fixture.Viewer, pack.Id, OntologyModelFileKind.Model, "m.ttl", model, default)).IsSuccess);
        Assert.Contains(".ttl", (await Service(fixture.Editor).UploadAsync(fixture.TenantId, fixture.Editor, pack.Id, OntologyModelFileKind.Model, "m.json", model, default)).Error!.Message);

        var first = (await Service(fixture.Editor).UploadAsync(fixture.TenantId, fixture.Editor, pack.Id, OntologyModelFileKind.Model, "sales.ttl", model, default)).Value!;
        Assert.Equal(("sales.ttl", 2, 0), (first.Model!.FileName, first.Summary!.ObjectTypes, first.Summary.BoundObjectTypes));
        var draftId = first.DraftVersionId!.Value;
        // An admin adds a policy in Lumora; the next upload keeps it.
        var account = (await Draft(draftId)).ObjectTypes.Single(type => type.ApiName == "StrategicAccount");
        Assert.True((await fixture.Commands(fixture.Editor).UpsertDefinitionAsync(fixture.TenantId, fixture.Editor, pack.Id, draftId,
            OntologyDefinitionKind.ObjectType, "StrategicAccount",
            OntologyServiceTests.Body(account with { Security = new ObjectSecurityDefinition(AllRowsRoles: [OntologyRole.Owner]) }), default)).IsSuccess);

        var mapped = (await Service(fixture.Editor).UploadAsync(fixture.TenantId, fixture.Editor, pack.Id, OntologyModelFileKind.Mapping, "sales.r2rml.ttl", mapping, default)).Value!;
        Assert.Equal((2, "sales.r2rml.ttl", draftId), (mapped.Summary!.BoundObjectTypes, mapped.Mapping!.FileName, mapped.DraftVersionId!.Value));
        Assert.True(mapped.Validation!.CanPublish, string.Join("; ", mapped.Validation.Issues.Select(issue => issue.Message)));
        var draft = await Draft(draftId);
        Assert.Equal([OntologyRole.Owner], draft.ObjectTypes.Single(type => type.ApiName == "StrategicAccount").Security!.AllRowsRoles);
        Assert.All(draft.Datasources, binding => Assert.Equal(OntologyBackingSourceKind.Sql, binding.Kind));

        var modelFile = mapped.Model!.FileId;
        var again = (await Service(fixture.Editor).UploadAsync(fixture.TenantId, fixture.Editor, pack.Id, OntologyModelFileKind.Model, "sales-2.ttl", model, default)).Value!;
        Assert.Contains(modelFile, store.Released);
        Assert.Equal(2, again.Summary!.BoundObjectTypes); // the stored mapping is applied to the new model

        var unmapped = (await Service(fixture.Editor).DeleteAsync(fixture.TenantId, fixture.Editor, pack.Id, OntologyModelFileKind.Mapping, default)).Value!;
        Assert.Null(unmapped.Mapping);
        Assert.Empty((await Draft(draftId)).Datasources);
        var removed = (await Service(fixture.Editor).DeleteAsync(fixture.TenantId, fixture.Editor, pack.Id, OntologyModelFileKind.Model, default)).Value!;
        Assert.Null(removed.Model);
        Assert.Null(removed.Summary);
        Assert.Empty((await Draft(draftId)).ObjectTypes);
        Assert.Equal(3, store.Released.Count); // first model, mapping, second model
    }

    internal sealed class NoAudit : IAuditLogWriter
    {
        public Task WriteAsync(AuditLogEntry entry, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    // Files kept in memory: Store and Read by id; Release records the id.
    internal sealed class MemoryFiles : IFileService
    {
        private readonly Dictionary<Guid, byte[]> bytes = [];
        public List<Guid> Released { get; } = [];

        public Task<FileEntity> StoreAsync(Guid tenantId, Guid userId, FilePurpose purpose, string name, string contentType,
            byte[] content, CancellationToken cancellationToken)
        {
            var file = new FileEntity
            {
                TenantId = tenantId,
                UploadedByUserId = userId,
                Purpose = purpose,
                Name = name,
                ContentType = contentType,
                SizeBytes = content.LongLength,
                Status = FileStatus.Available
            };
            bytes[file.Id] = content;
            return Task.FromResult(file);
        }

        public Task<byte[]?> ReadAsync(Guid tenantId, Guid fileId, long maxBytes, CancellationToken cancellationToken) =>
            Task.FromResult(bytes.TryGetValue(fileId, out var content) ? content : null);

        public Task<bool> ReleaseAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken)
        {
            Released.Add(fileId);
            bytes.Remove(fileId);
            return Task.FromResult(true);
        }

        public FileEntity CreatePending(Guid tenantId, Guid userId, FilePurpose purpose, string name, string contentType, long sizeBytes) =>
            throw new NotSupportedException();
        public Task CompleteAsync(FileEntity file, byte[] content, string? etag, CancellationToken cancellationToken) => throw new NotSupportedException();
        public FileEntity Adopt(Guid tenantId, Guid userId, FilePurpose purpose, string name, string contentType, string blobName,
            byte[] content, string? etag) => throw new NotSupportedException();
        public Task<IReadOnlyList<FileDerivedArtifactEntity>> ListTablesAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<(string Text, bool Truncated)?> ReadTextAsync(Guid tenantId, Guid fileId, int maxChars, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<(FileDerivedArtifactEntity Table, byte[] Bytes)?> ReadTableAsync(Guid tenantId, Guid fileId, Guid tableId,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>The made-up bike rental sample (Samples/Ontology), copied next to the tests.</summary>
    internal static (string Model, string Mapping) BikeRentalSample()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Samples", "Ontology");
        return (File.ReadAllText(Path.Combine(folder, "bike-rental.ttl")), File.ReadAllText(Path.Combine(folder, "bike-rental.r2rml.ttl")));
    }

    [Fact]
    public void The_bike_rental_sample_converts_without_errors()
    {
        var (model, mapping) = BikeRentalSample();
        var result = OntologyTurtleConverter.Convert(model, mapping, Pack);
        Assert.Null(result.Error);
        var report = result.Report!;
        foreach (var warning in report.Warnings) output.WriteLine("warning: " + warning);
        var issues = OntologyModelValidator.Validate(result.Model!, new HashSet<string>());
        foreach (var issue in issues) output.WriteLine($"{issue.Severity} {issue.Code} {issue.Path}: {issue.Message}");
        Assert.Equal((6, 24, 8, 2, 6), (report.ObjectTypes, report.Properties, report.LinkTypes, report.ValueTypes, report.BoundObjectTypes));
        Assert.Equal(("Bike Rental", "1.0.0"), (report.OntologyLabel, report.OntologyVersion));
        Assert.Empty(report.Warnings);
        var station = result.Model!.ObjectTypes.Single(type => type.ApiName == "Station");
        Assert.Equal("Trạm xe", station.Labels!["vi"]);
        Assert.Equal("docks", station.Properties.Single(property => property.ApiName == "dock_count").Unit);
        Assert.Equal("Trip analytics", station.Properties.Single(property => property.ApiName == "trips_last_30_days").SourceSystem);
        Assert.Equal("BikeStatus", result.Model.ObjectTypes.Single(type => type.ApiName == "Bike").Properties.Single(property => property.ApiName == "status").ValueType);
        Assert.Equal(2, result.Model.Datasources.Single(source => source.ObjectType == "Station").SqlSources!.Count);
        Assert.Contains(result.Model.LinkTypes, link => link.ApiName == "Area_parent_area" && link.Source.ObjectType == "Area" && link.Target.ObjectType == "Area");
        Assert.DoesNotContain(issues, issue => issue.Severity == OntologyIssueSeverity.Error);
    }
}
