using System.Text;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>Phase 13: parity with the earlier ontology product (names, generated spec, sharing).</summary>
public sealed class Phase13Tests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static string ModelText(string vi = "x") => Phase12Tests.Model.Replace("{vi}", vi, StringComparison.Ordinal);

    [Fact]
    public void Names_stay_as_the_model_writes_them()
    {
        var model = OntologyTurtleConverter.Convert(ModelText(), Phase12Tests.Mapping, Phase12Tests.Pack).Model!;
        Assert.Equal(["Customer", "StrategicAccount"], model.ObjectTypes.Select(type => type.ApiName).Order());
        var account = model.ObjectTypes.Single(type => type.ApiName == "StrategicAccount");
        Assert.Contains(account.Properties, property => property.ApiName == "plan_amount");
        var link = model.LinkTypes.Single(item => item.ApiName == "Customer_strategic_account");
        Assert.Equal(("customers", "strategic_account"), (link.Source.ApiName, link.Target.ApiName));
        Assert.Equal("CustomerStatus", Assert.Single(model.ValueTypes).ApiName);
        Assert.Equal(("business_segment", "customer"), (OntologyTurtleConverter.Snake("BusinessSegment"), OntologyTurtleConverter.Snake("Customer")));
        // camelCase names from earlier packs stay valid.
        Assert.Matches(OntologyModelValidator.TypeName(), "estimateProject");
        Assert.DoesNotMatch(OntologyModelValidator.TypeName(), "1bad");
    }

    [Fact]
    public void The_generated_spec_carries_other_names_units_sources_code_lists_and_tables()
    {
        var garbled = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes("Tài khoản chiến lược"));
        var converted = OntologyTurtleConverter.Convert(ModelText(garbled), Phase12Tests.Mapping, Phase12Tests.Pack);
        var spec = OntologySpecGenerator.Generate(converted.Model!, converted.Report);
        Assert.Contains("# Sales Planning 0.1", spec);
        Assert.Contains("### `StrategicAccount` Strategic Account (Tài khoản chiến lược)", spec);
        Assert.Contains("Tables: sales.customer_group, sales.metrics.", spec);
        Assert.Contains("- `plan_amount` (USD, Salesforce)", spec);
        Assert.Contains("`status` (codes: CustomerStatus)", spec);
        Assert.Contains("- `CustomerStatus` Customer status: ACTIVE, INACTIVE", spec);
        Assert.True(spec.Length <= OntologyPackContext.MaxSpecLength);
        Assert.Equal(["sales.daily_snapshot", "sales.opportunity"], OntologySpecGenerator.Tables(
            """
            WITH a AS (SELECT max(d) AS as_of FROM sales.daily_snapshot p) SELECT CAST(EXTRACT(YEAR FROM as_of) AS integer)
            FROM a JOIN LATERAL unnest(c.d) u ON true JOIN sales.opportunity o ON o.id = 1 WHERE k.d IN (SELECT 1 FROM m.asof)
            """));
    }

    [Fact]
    public async Task Uploads_generate_the_spec_keep_a_hand_edited_one_and_regenerate_on_request()
    {
        using var fixture = new OntologyServiceTests.Fixture();
        var pack = (await fixture.Commands(fixture.Editor).CreateAsync(fixture.TenantId, fixture.Editor,
            new CreateOntologyPackRequest("Sales", "Sales"), default)).Value!;
        var service = Files(fixture, fixture.Editor);
        var model = Encoding.UTF8.GetBytes(ModelText());

        var first = (await service.UploadAsync(fixture.TenantId, fixture.Editor, pack.Id, OntologyModelFileKind.Model, "sales.ttl", model, default)).Value!;
        Assert.Equal(OntologySpecGenerationStatus.Generated, first.SpecGeneration!.Status);
        Assert.NotNull(first.SpecGeneration.ModelSha256);
        var draftId = first.DraftVersionId!.Value;
        Assert.Contains("`StrategicAccount`", await SpecAsync(fixture, pack.Id, draftId));

        // A spec edited by hand is kept by the next upload.
        Assert.True((await fixture.Commands(fixture.Editor).UpdateDraftAsync(fixture.TenantId, fixture.Editor, pack.Id, draftId,
            new UpdateOntologyVersionRequest("Hand-written notes.", null), default)).IsSuccess);
        var mapped = (await service.UploadAsync(fixture.TenantId, fixture.Editor, pack.Id, OntologyModelFileKind.Mapping, "sales.r2rml.ttl",
            Encoding.UTF8.GetBytes(Phase12Tests.Mapping), default)).Value!;
        Assert.Equal(OntologySpecGenerationStatus.KeptEdited, mapped.SpecGeneration!.Status);
        Assert.NotNull(mapped.SpecGeneration.MappingSha256);
        Assert.Equal("Hand-written notes.", await SpecAsync(fixture, pack.Id, draftId));

        var regenerated = (await service.RegenerateSpecAsync(fixture.TenantId, fixture.Editor, pack.Id, default)).Value!;
        Assert.Equal(OntologySpecGenerationStatus.Generated, regenerated.SpecGeneration!.Status);
        Assert.Contains("Tables: sales.customer_group", await SpecAsync(fixture, pack.Id, draftId));
        // Generated again with no edit in between: the next upload replaces it.
        var again = (await service.UploadAsync(fixture.TenantId, fixture.Editor, pack.Id, OntologyModelFileKind.Model, "sales-2.ttl", model, default)).Value!;
        Assert.Equal(OntologySpecGenerationStatus.Generated, again.SpecGeneration!.Status);
    }

    [Fact]
    public async Task Sharing_grants_permissions_per_ontology_without_escalation()
    {
        using var fixture = new OntologyServiceTests.Fixture();
        foreach (var user in fixture.Db.User.Where(user => true).ToList()) user.IsActive = true;
        foreach (var userId in new[] { fixture.Owner, fixture.Editor, fixture.Viewer, fixture.Outsider })
            fixture.Db.Add(new TenantUserEntity { TenantId = fixture.TenantId, UserId = userId, Status = TenantUserStatus.Active });
        await fixture.Db.SaveChangesAsync();
        // The Editor creates the pack and so owns it (every permission, including publish and share).
        var pack = (await fixture.Commands(fixture.Editor).CreateAsync(fixture.TenantId, fixture.Editor,
            new CreateOntologyPackRequest("Sales", "Sales"), default)).Value!;
        Assert.Equal((true, true), (pack.Access.IsOwner, pack.Access.CanShare));
        Assert.Equal(fixture.Editor, pack.OwnerUserId);
        OntologyPackShareService Shares(Guid user) => new(new OntologyPackRepository(fixture.Db), OntologyTestServices.Access(fixture.Db, user),
            new Phase12Tests.NoAudit(), NullLogger<OntologyPackShareService>.Instance);

        // Not shared: the pack does not exist for the outsider.
        Assert.Equal(OntologyErrors.PackNotFound, (await fixture.Queries(fixture.Outsider).GetAsync(fixture.TenantId, fixture.Outsider, pack.Id, default)).Error);
        Assert.Contains(fixture.Outsider, (await Shares(fixture.Editor).ListCandidatesAsync(fixture.TenantId, fixture.Editor, pack.Id, null, default)).Value!.Select(p => p.UserId));

        var shared = (await Shares(fixture.Editor).SetAsync(fixture.TenantId, fixture.Editor, pack.Id, fixture.Outsider,
            new SetOntologyPackShareRequest([OntologyPackPermissionNames.Share]), default)).Value!;
        Assert.Equal([OntologyPackPermissionNames.View, OntologyPackPermissionNames.Share], shared.Shares.Single(share => share.UserId == fixture.Outsider).Permissions);
        var seen = (await fixture.Queries(fixture.Outsider).GetAsync(fixture.TenantId, fixture.Outsider, pack.Id, default)).Value!;
        Assert.Equal((false, false, true), (seen.Access.CanEdit, seen.Access.IsOwner, seen.Access.CanShare));
        Assert.Equal([pack.Id], (await fixture.Queries(fixture.Outsider).ListSharedWithMeAsync(fixture.TenantId, fixture.Outsider, default)).Value!.Select(p => p.Id));
        // View only: editing is refused; sharing a permission one does not hold is refused (no escalation).
        var files = Files(fixture, fixture.Outsider);
        Assert.Equal(OntologyErrors.AccessDenied, (await files.UploadAsync(fixture.TenantId, fixture.Outsider, pack.Id, OntologyModelFileKind.Model, "m.ttl",
            Encoding.UTF8.GetBytes(ModelText()), default)).Error);
        Assert.Equal(OntologyErrors.AccessDenied, (await Shares(fixture.Outsider).SetAsync(fixture.TenantId, fixture.Outsider, pack.Id, fixture.Viewer,
            new SetOntologyPackShareRequest([OntologyPackPermissionNames.Manage]), default)).Error);

        // The owner grants Manage: the outsider can now upload the model.
        await Shares(fixture.Editor).SetAsync(fixture.TenantId, fixture.Editor, pack.Id, fixture.Outsider,
            new SetOntologyPackShareRequest([OntologyPackPermissionNames.Manage, OntologyPackPermissionNames.Share]), default);
        Assert.True((await files.UploadAsync(fixture.TenantId, fixture.Outsider, pack.Id, OntologyModelFileKind.Model, "m.ttl",
            Encoding.UTF8.GetBytes(ModelText()), default)).IsSuccess);
        // The owner cannot be changed, nor can people outside the organization be added; unknown permissions are refused.
        Assert.False((await Shares(fixture.Editor).SetAsync(fixture.TenantId, fixture.Editor, pack.Id, fixture.Editor, new([OntologyPackPermissionNames.View]), default)).IsSuccess);
        Assert.False((await Shares(fixture.Editor).SetAsync(fixture.TenantId, fixture.Editor, pack.Id, fixture.Admin, new([OntologyPackPermissionNames.View]), default)).IsSuccess);
        Assert.False((await Shares(fixture.Editor).SetAsync(fixture.TenantId, fixture.Editor, pack.Id, fixture.Viewer, new(["ONTO_ALL"]), default)).IsSuccess);
        // A workspace Viewer gets Publish through a share.
        await Shares(fixture.Editor).SetAsync(fixture.TenantId, fixture.Editor, pack.Id, fixture.Viewer, new([OntologyPackPermissionNames.Publish]), default);
        Assert.True((await fixture.Queries(fixture.Viewer).GetAsync(fixture.TenantId, fixture.Viewer, pack.Id, default)).Value!.Access.CanPublish);
        // 2026-11-27: the list shows who it is shared with to those who may share it (the owner here), not to the Viewer.
        var listed = (await fixture.Queries(fixture.Editor).ListAsync(fixture.TenantId, fixture.Editor, default)).Value!.Single(p => p.Id == pack.Id);
        var dialog = (await Shares(fixture.Editor).ListAsync(fixture.TenantId, fixture.Editor, pack.Id, default)).Value!.Shares;
        Assert.Equal(dialog.Count, listed.Sharing!.Count);
        Assert.Equal(Math.Min(3, dialog.Count), listed.Sharing.People.Count);
        Assert.Contains(listed.Sharing.People, person => person.UserId == fixture.Viewer);
        Assert.Null((await fixture.Queries(fixture.Viewer).ListAsync(fixture.TenantId, fixture.Viewer, default)).Value!
            .Single(p => p.Id == pack.Id).Sharing);

        // Removing the share hides the pack again.
        await Shares(fixture.Editor).RemoveAsync(fixture.TenantId, fixture.Editor, pack.Id, fixture.Outsider, default);
        Assert.Equal(OntologyErrors.PackNotFound, (await fixture.Queries(fixture.Outsider).GetAsync(fixture.TenantId, fixture.Outsider, pack.Id, default)).Error);
        Assert.Empty((await fixture.Queries(fixture.Outsider).ListSharedWithMeAsync(fixture.TenantId, fixture.Outsider, default)).Value!);
    }

    // 2026-11-27: an ontology shared with a department reaches its direct members; leaving the department takes it away.
    [Fact]
    public async Task Sharing_with_a_department_reaches_its_members_and_adds_to_their_own_share()
    {
        using var fixture = new OntologyServiceTests.Fixture();
        foreach (var user in fixture.Db.User.Where(user => true).ToList()) user.IsActive = true;
        foreach (var userId in new[] { fixture.Owner, fixture.Editor, fixture.Viewer, fixture.Outsider })
            fixture.Db.Add(new TenantUserEntity { TenantId = fixture.TenantId, UserId = userId, Status = TenantUserStatus.Active });
        var mechanics = new DepartmentEntity { TenantId = fixture.TenantId, Name = "Mechanics" };
        var outsideTenant = new DepartmentEntity { TenantId = Guid.NewGuid(), Name = "Other shop" };
        fixture.Db.AddRange(mechanics, outsideTenant,
            new DepartmentMemberEntity { TenantId = fixture.TenantId, DepartmentId = mechanics.Id, UserId = fixture.Outsider });
        await fixture.Db.SaveChangesAsync();
        var pack = (await fixture.Commands(fixture.Editor).CreateAsync(fixture.TenantId, fixture.Editor,
            new CreateOntologyPackRequest("Fleet", "Fleet"), default)).Value!;
        OntologyPackShareService Shares(Guid user) => new(new OntologyPackRepository(fixture.Db), OntologyTestServices.Access(fixture.Db, user),
            new Phase12Tests.NoAudit(), NullLogger<OntologyPackShareService>.Instance);

        Assert.Equal([mechanics.Id], (await Shares(fixture.Editor).ListDepartmentCandidatesAsync(fixture.TenantId, fixture.Editor, pack.Id, null, default))
            .Value!.Select(department => department.DepartmentId));
        var shared = (await Shares(fixture.Editor).SetDepartmentAsync(fixture.TenantId, fixture.Editor, pack.Id, mechanics.Id,
            new SetOntologyPackShareRequest([OntologyPackPermissionNames.Manage]), default)).Value!;
        var department = Assert.Single(shared.Departments!);
        Assert.Equal(("Mechanics", 1), (department.Name, department.MemberCount));
        Assert.Equal([OntologyPackPermissionNames.View, OntologyPackPermissionNames.Manage], department.Permissions);
        Assert.Empty((await Shares(fixture.Editor).ListDepartmentCandidatesAsync(fixture.TenantId, fixture.Editor, pack.Id, null, default)).Value!);
        Assert.False((await Shares(fixture.Editor).SetDepartmentAsync(fixture.TenantId, fixture.Editor, pack.Id, outsideTenant.Id,
            new SetOntologyPackShareRequest([OntologyPackPermissionNames.View]), default)).IsSuccess);

        // The member of the department can now edit; their own Share permission adds to it (the union).
        var seen = (await fixture.Queries(fixture.Outsider).GetAsync(fixture.TenantId, fixture.Outsider, pack.Id, default)).Value!;
        Assert.Equal((true, false), (seen.Access.CanEdit, seen.Access.CanShare));
        Assert.Equal([pack.Id], (await fixture.Queries(fixture.Outsider).ListSharedWithMeAsync(fixture.TenantId, fixture.Outsider, default)).Value!
            .Select(p => p.Id));
        await Shares(fixture.Editor).SetAsync(fixture.TenantId, fixture.Editor, pack.Id, fixture.Outsider,
            new SetOntologyPackShareRequest([OntologyPackPermissionNames.Share]), default);
        seen = (await fixture.Queries(fixture.Outsider).GetAsync(fixture.TenantId, fixture.Outsider, pack.Id, default)).Value!;
        Assert.Equal((true, true), (seen.Access.CanEdit, seen.Access.CanShare));
        // Nobody grants a department more than they hold: the outsider (no Publish) cannot give Publish.
        Assert.Equal(OntologyErrors.AccessDenied, (await Shares(fixture.Outsider).SetDepartmentAsync(fixture.TenantId, fixture.Outsider, pack.Id,
            mechanics.Id, new SetOntologyPackShareRequest([OntologyPackPermissionNames.Publish]), default)).Error);

        // The list shows the department next to the people.
        var listed = (await fixture.Queries(fixture.Editor).ListAsync(fixture.TenantId, fixture.Editor, default)).Value!.Single(p => p.Id == pack.Id);
        Assert.Equal(("Mechanics", 1), (listed.Sharing!.Departments!.Single().Name, listed.Sharing.Departments!.Single().MemberCount));

        // Leaving the department (and losing the own share) takes the ontology away; removing the department share too.
        await Shares(fixture.Editor).RemoveAsync(fixture.TenantId, fixture.Editor, pack.Id, fixture.Outsider, default);
        fixture.Db.RemoveRange(fixture.Db.Set<DepartmentMemberEntity>().Where(member => member.UserId == fixture.Outsider));
        await fixture.Db.SaveChangesAsync();
        Assert.Equal(OntologyErrors.PackNotFound, (await fixture.Queries(fixture.Outsider).GetAsync(fixture.TenantId, fixture.Outsider, pack.Id, default)).Error);
        Assert.Empty((await Shares(fixture.Editor).RemoveDepartmentAsync(fixture.TenantId, fixture.Editor, pack.Id, mechanics.Id, default)).Value!.Departments!);
    }

    [Fact]
    public void The_spec_from_the_bike_rental_sample_names_types_in_vietnamese_and_lists_tables()
    {
        var (model, mapping) = Phase12Tests.BikeRentalSample();
        var converted = OntologyTurtleConverter.Convert(model, mapping, Phase12Tests.Pack);
        var result = converted.Model!;
        Assert.Contains(result.ObjectTypes, type => type.ApiName == "BikeModel" && type.Properties.Any(property => property.ApiName == "frame_size"));
        Assert.Contains(result.LinkTypes, link => link.ApiName == "Bike_home_station" && link.Target.ApiName == "home_station" && link.Source.ApiName == "bikes");
        var spec = OntologySpecGenerator.Generate(result, converted.Report);
        output.WriteLine(spec);
        Assert.True(spec.Length <= OntologyPackContext.MaxSpecLength, spec.Length.ToString());
        Assert.Contains("Trạm xe", spec);
        Assert.Contains("rental.station", spec);
        Assert.Contains("rental.trip", spec);
        Assert.Contains("AVAILABLE", spec);
        Assert.DoesNotContain("[Generated spec shortened]", spec);
    }

    private static OntologyModelFileService Files(OntologyServiceTests.Fixture fixture, Guid user) => new(new OntologyPackRepository(fixture.Db),
        OntologyTestServices.Access(fixture.Db, user), new OntologyServiceTests.FunctionCatalog(), new Phase12Tests.MemoryFiles(),
        new Phase12Tests.NoAudit(), NullLogger<OntologyModelFileService>.Instance);

    private static async Task<string?> SpecAsync(OntologyServiceTests.Fixture fixture, Guid packId, Guid versionId) =>
        (await fixture.Db.OntologyPackVersion.AsNoTracking().SingleAsync(version => version.PackId == packId && version.Id == versionId)).OperationalSpec;
}
