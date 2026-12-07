using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Xunit;

namespace Lumora.Core.Tests;

// Phase 15 (P15-D2): access to an ontology comes from its owner, a share or CAN_MANAGE_ONTOLOGY; the tenant is the only
// boundary, so there are no workspaces.
public sealed class OntologyAccessTests
{
    [Fact]
    public async Task Owner_share_and_administrator_decide_access_and_everyone_else_sees_nothing()
    {
        using var db = InMemoryAppDb.Create();
        var (tenantId, owner, editor, viewer, outsider, admin) =
            (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var pack = new OntologyPackEntity { TenantId = tenantId, ApiName = "Sales", DisplayName = "Sales", CreatedByUserId = owner };
        db.Add(pack);
        await db.SaveChangesAsync();
        await OntologyTestServices.ShareAsync(db, tenantId, pack.Id, (editor, OntologyRole.Editor), (viewer, OntologyRole.Viewer));

        async Task<OntologyRole?> Role(Guid user, params string[] permissions) =>
            await OntologyTestServices.Access(db, user, permissions).GetRoleAsync(pack, user, default);
        Assert.Equal(OntologyRole.Owner, await Role(owner));
        Assert.Equal(OntologyRole.Editor, await Role(editor));
        Assert.Equal(OntologyRole.Viewer, await Role(viewer));
        Assert.Null(await Role(outsider));
        Assert.Equal(OntologyRole.Owner, await Role(admin, Permissions.Ontology.Manage));

        var viewerAccess = OntologyTestServices.Access(db, viewer);
        Assert.Null(await viewerAccess.AuthorizeAsync(pack, viewer, OntologyAccessRequirement.View, default));
        Assert.Equal(OntologyErrors.AccessDenied, await viewerAccess.AuthorizeAsync(pack, viewer, OntologyAccessRequirement.Edit, default));
        Assert.Equal(OntologyErrors.AccessDenied,
            await OntologyTestServices.Access(db, editor).AuthorizeAsync(pack, editor, OntologyAccessRequirement.Manage, default));
        Assert.Equal(OntologyErrors.PackNotFound,
            await OntologyTestServices.Access(db, outsider).AuthorizeAsync(tenantId, outsider, pack.Id, OntologyAccessRequirement.View, default));

        // The administrator override counts only for the signed-in caller, never for someone a background job acts for.
        Assert.Null(await OntologyTestServices.Access(db, Guid.Empty, Permissions.Ontology.Manage).GetRoleAsync(pack, outsider, default));
        Assert.True(OntologyTestServices.Access(db, editor, Permissions.Ontology.Create).CanCreate(editor));
        Assert.False(OntologyTestServices.Access(db, viewer).CanCreate(viewer));
    }
}
