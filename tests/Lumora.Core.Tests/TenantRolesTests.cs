using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Tenants.Contracts;
using Lumora.Core.Application.Features.Tenants.Services;
using Lumora.Core.Application.Features.Tenants.Validators;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Repositories;
using Lumora.Identity.Platform.Abstractions.Contracts;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>
/// Roles per tenant (2026-11-26): permissions come from platform roles plus the roles held in the current tenant; each
/// tenant sees the built-in roles and its own; nobody gives what they do not have; the tenant creator is its Owner.
/// </summary>
public sealed class TenantRolesTests
{
    [Fact]
    public async Task Permissions_follow_the_current_tenant_and_platform_roles_count_everywhere()
    {
        using var fixture = await Fixture.CreateAsync();
        var access = new UserRoleRepository(fixture.Db);

        var inBikes = await access.ListPermissionCodesByUserIdAsync(fixture.Owner.Id, fixture.Bikes.Id);
        Assert.Contains(Permissions.Role.Create, inBikes);
        Assert.DoesNotContain(Permissions.Tenant.Create, inBikes);
        var inScooters = await access.ListPermissionCodesByUserIdAsync(fixture.Owner.Id, fixture.Scooters.Id);
        Assert.DoesNotContain(Permissions.Role.Create, inScooters);
        Assert.Contains(Permissions.Agent.Chat, inScooters);
        Assert.Empty(await access.ListPermissionCodesByUserIdAsync(fixture.Owner.Id, null));
        Assert.Equal([DefaultRoles.Owner], await access.ListRoleNamesByUserIdAsync(fixture.Owner.Id, fixture.Bikes.Id));

        var platform = await access.ListPermissionCodesByUserIdAsync(fixture.PlatformAdmin.Id, fixture.Scooters.Id);
        Assert.Contains(Permissions.Tenant.Create, platform);
        Assert.DoesNotContain(Permissions.Agent.Create, platform);

        fixture.OwnerInBikes.Status = TenantUserStatus.Suspended;
        await fixture.Db.SaveChangesAsync();
        Assert.Empty(await access.ListPermissionCodesByUserIdAsync(fixture.Owner.Id, fixture.Bikes.Id));
    }

    [Fact]
    public async Task A_tenant_sees_the_built_in_roles_and_its_own_and_platform_roles_only_with_the_platform_permission()
    {
        using var fixture = await Fixture.CreateAsync();
        fixture.Db.Add(new RoleEntity { Name = "Mechanic", TenantId = fixture.Scooters.Id });
        await fixture.Db.SaveChangesAsync();

        var owner = await fixture.Roles(fixture.Actor(fixture.Owner, fixture.Bikes)).GetRolesAsync(new PageQuery { Page = 1, PageSize = 100 }, default);
        Assert.Equal([DefaultRoles.Member, DefaultRoles.Owner, DefaultRoles.Admin], owner.Data.Select(role => role.Name));
        Assert.All(owner.Data, role => Assert.True(role.IsBuiltIn));
        Assert.All(owner.Data, role => Assert.False(role.IsEditable));

        var platformAdmin = await fixture.Roles(fixture.Actor(fixture.PlatformAdmin, fixture.Scooters))
            .GetRolesAsync(new PageQuery { Page = 1, PageSize = 100 }, default);
        Assert.Equal([DefaultRoles.SuperAdmin, DefaultRoles.Member, DefaultRoles.Owner, DefaultRoles.Admin, "Mechanic"],
            platformAdmin.Data.Select(role => role.Name));
        Assert.Equal("Platform", platformAdmin.Data[0].Scope);
    }

    [Fact]
    public async Task A_tenant_changes_only_its_own_roles_and_never_gives_a_permission_it_lacks()
    {
        using var fixture = await Fixture.CreateAsync();
        var admin = fixture.Actor(fixture.Member, fixture.Bikes, Permissions.Role.Create, Permissions.Role.Assign, Permissions.Agent.Chat);
        var roles = fixture.Roles(admin);
        var chat = await fixture.PermissionId(Permissions.Agent.Chat);

        var created = await roles.CreateAsync(new CreateRoleRequest("Front desk", null, [chat]), default);
        Assert.True(created.IsSuccess);
        Assert.Equal(fixture.Bikes.Id, (await fixture.Db.Role.SingleAsync(role => role.Id == created.Value!.Id)).TenantId);
        Assert.Equal(RoleErrors.PermissionNotHeld, (await roles.CreateAsync(
            new CreateRoleRequest("Fleet", null, [await fixture.PermissionId(Permissions.Agent.Create)]), default)).Error);
        Assert.Equal(RoleErrors.WrongScope, (await roles.CreateAsync(
            new CreateRoleRequest("Tenants", null, [await fixture.PermissionId(Permissions.Tenant.Create)]), default)).Error);
        Assert.Equal(RoleErrors.ReadOnly, (await roles.CreateAsync(new CreateRoleRequest("Ops", null, [], "Platform"), default)).Error);
        Assert.Equal(RoleErrors.Duplicate, (await roles.CreateAsync(new CreateRoleRequest("owner", null, []), default)).Error);
        Assert.Equal(RoleErrors.ReadOnly,
            (await roles.SetPermissionsAsync(DefaultRoles.MemberId, new SetRolePermissionsRequest([chat]), default)).Error);
        Assert.Equal(RoleErrors.OwnerFixed,
            (await roles.SetPermissionsAsync(DefaultRoles.OwnerId, new SetRolePermissionsRequest([chat]), default)).Error);

        // Another tenant does not see the role at all.
        Assert.Equal(RoleErrors.NotFound, (await fixture.Roles(fixture.Actor(fixture.Owner, fixture.Scooters,
            Permissions.Role.Update)).UpdateAsync(created.Value!.Id, new UpdateRoleRequest("Renamed", null), default)).Error);
    }

    [Fact]
    public async Task Roles_are_given_in_the_current_tenant_within_the_givers_permissions_and_the_last_owner_stays()
    {
        using var fixture = await Fixture.CreateAsync();
        var ownerPermissions = await new UserRoleRepository(fixture.Db).ListPermissionCodesByUserIdAsync(fixture.Owner.Id, fixture.Bikes.Id);
        var owner = fixture.Assignments(fixture.Actor(fixture.Owner, fixture.Bikes, [.. ownerPermissions]));

        Assert.True((await owner.AssignAsync(fixture.Member.Id, new(fixture.Member.Id, DefaultRoles.AdminId, null), default)).IsSuccess);
        var access = new UserRoleRepository(fixture.Db);
        Assert.Contains(Permissions.User.View, await access.ListPermissionCodesByUserIdAsync(fixture.Member.Id, fixture.Bikes.Id));
        Assert.DoesNotContain(Permissions.User.View, await access.ListPermissionCodesByUserIdAsync(fixture.Member.Id, fixture.Scooters.Id));
        Assert.Equal(UserRoleErrors.PlatformRoleForbidden,
            (await owner.AssignAsync(fixture.Member.Id, new(fixture.Member.Id, DefaultRoles.SuperAdminId, null), default)).Error);
        Assert.Equal(UserRoleErrors.NotMember,
            (await owner.AssignAsync(fixture.Outsider.Id, new(fixture.Outsider.Id, DefaultRoles.MemberId, null), default)).Error);

        // Someone without every Owner permission cannot hand out Owner.
        var helper = fixture.Assignments(fixture.Actor(fixture.Member, fixture.Bikes, Permissions.Role.Assign, Permissions.User.View));
        Assert.Equal(RoleErrors.PermissionNotHeld,
            (await helper.AssignAsync(fixture.Member.Id, new(fixture.Member.Id, DefaultRoles.OwnerId, null), default)).Error);

        // The only Owner cannot take Owner away from themselves... while the Admin given above keeps the tenant
        // administrable, so it works; without that Admin it is refused.
        Assert.True((await owner.RemoveAsync(fixture.Member.Id, DefaultRoles.AdminId, default)).IsSuccess);
        Assert.Equal(RoleErrors.LastAdministrator, (await owner.RemoveAsync(fixture.Owner.Id, DefaultRoles.OwnerId, default)).Error);
    }

    [Fact]
    public async Task Creating_a_tenant_makes_the_creator_its_owner_and_removing_someone_drops_their_roles()
    {
        using var fixture = await Fixture.CreateAsync();
        var tenants = new TenantManagementService(new TenantRepository(fixture.Db), new TenantUserRepository(fixture.Db),
            fixture.Actor(fixture.Outsider, null, Permissions.Tenant.Create), new SavingUnitOfWork(fixture.Db),
            new CreateTenantRequestValidator(), new UpdateTenantRequestValidator(),
            new CreateTenantDomainRequestValidator(), new UpdateTenantDomainRequestValidator());
        var created = await tenants.CreateAsync(new CreateTenantRequest("Helmet shop", "helmet-shop", null, null,
            TenantAccessMode.Private), default);
        Assert.True(created.IsSuccess, created.Error?.Message);
        var membership = await fixture.Db.TenantUser.Include(row => row.Roles)
            .SingleAsync(row => row.TenantId == created.Value!.Id && row.UserId == fixture.Outsider.Id);
        Assert.Equal((TenantUserStatus.Active, true), (membership.Status, membership.IsDefault));
        Assert.Equal(DefaultRoles.OwnerId, Assert.Single(membership.Roles).RoleId);
        Assert.Contains(Permissions.Role.Create,
            await new UserRoleRepository(fixture.Db).ListPermissionCodesByUserIdAsync(fixture.Outsider.Id, created.Value!.Id));

        var users = new UserManagementService(new UserRepository(fixture.Db, []), new SavingUnitOfWork(fixture.Db),
            new UserRoleRepository(fixture.Db), new TenantUserRepository(fixture.Db));
        Assert.True((await users.RemoveFromTenantAsync(fixture.Bikes.Id, fixture.Member.Id, fixture.Owner.Id, default)).IsSuccess);
        fixture.Db.ChangeTracker.Clear();
        Assert.Equal(TenantUserStatus.Removed,
            (await fixture.Db.TenantUser.SingleAsync(row => row.TenantId == fixture.Bikes.Id && row.UserId == fixture.Member.Id)).Status);
        Assert.Empty(await new UserRoleRepository(fixture.Db).ListPermissionCodesByUserIdAsync(fixture.Member.Id, fixture.Bikes.Id));
        Assert.Equal(UserErrors.NotFound,
            (await users.RemoveFromTenantAsync(fixture.Bikes.Id, fixture.Member.Id, fixture.Owner.Id, default)).Error);

        var list = await new UserQueryService(new UserRepository(fixture.Db, []), new TenantUserRepository(fixture.Db))
            .ListPaginationAsync(fixture.Bikes.Id, new PageQuery { Page = 1, PageSize = 20 }, default);
        Assert.Equal([fixture.Owner.Email], list.Value!.Data.Select(user => user.Email));
        Assert.Equal("Active", list.Value.Data[0].MembershipStatus);
    }

    // 2026-12-06: nobody manages a role or a person holding permissions they do not have (AuthorityGuard).
    [Fact]
    public async Task A_member_given_manage_roles_cannot_take_anything_from_the_owner()
    {
        using var fixture = await Fixture.CreateAsync();
        var access = new UserRoleRepository(fixture.Db);
        var memberCodes = await access.ListPermissionCodesByUserIdAsync(fixture.Member.Id, fixture.Bikes.Id);
        var helper = fixture.Actor(fixture.Member, fixture.Bikes,
            [.. memberCodes, Permissions.Role.Assign, Permissions.Role.View, Permissions.User.View]);

        Assert.Equal(RoleErrors.PermissionNotHeld,
            (await fixture.Assignments(helper).RemoveAsync(fixture.Owner.Id, DefaultRoles.OwnerId, default)).Error);
        // A role the helper holds still cannot be given to, or taken from, someone above them.
        Assert.Equal(RoleErrors.HigherAuthority, (await fixture.Assignments(helper).AssignAsync(fixture.Owner.Id,
            new(fixture.Owner.Id, DefaultRoles.MemberId, null), default)).Error);
        Assert.Contains(Permissions.Role.Assign, await access.ListPermissionCodesByUserIdAsync(fixture.Owner.Id, fixture.Bikes.Id));

        var users = new UserManagementService(new UserRepository(fixture.Db, []), new SavingUnitOfWork(fixture.Db), access,
            new TenantUserRepository(fixture.Db), new AuthorityGuard(helper, access));
        Assert.Equal(RoleErrors.HigherAuthority,
            (await users.SetActiveAsync(fixture.Bikes.Id, fixture.Owner.Id, fixture.Member.Id, false, default)).Error);
        Assert.Equal(RoleErrors.HigherAuthority,
            (await users.RemoveFromTenantAsync(fixture.Bikes.Id, fixture.Owner.Id, fixture.Member.Id, default)).Error);
        Assert.Equal(TenantUserStatus.Active, fixture.OwnerInBikes.Status);
    }

    [Fact]
    public async Task Manage_platform_roles_alone_cannot_strip_a_SuperAdmin_or_give_what_it_lacks()
    {
        using var fixture = await Fixture.CreateAsync();
        var manager = fixture.Actor(fixture.Member, fixture.Bikes,
            Permissions.Role.ManagePlatformRoles, Permissions.Role.Assign, Permissions.Role.View, Permissions.Role.Create);

        var removed = await fixture.Assignments(manager).RemoveAsync(fixture.PlatformAdmin.Id, DefaultRoles.SuperAdminId, default);
        Assert.False(removed.IsSuccess);
        Assert.Contains(removed.Error, new[] { RoleErrors.PermissionNotHeld, RoleErrors.HigherAuthority });
        Assert.True(await fixture.Db.UserRole.AnyAsync(row =>
            row.UserId == fixture.PlatformAdmin.Id && row.RoleId == DefaultRoles.SuperAdminId));

        // Before 2026-12-06 "Manage platform roles" could give any permission; now only those it holds.
        Assert.Equal(RoleErrors.PermissionNotHeld, (await fixture.Roles(manager).CreateAsync(new CreateRoleRequest("Ops", null,
            [await fixture.PermissionId(Permissions.Tenant.Create)], "Platform"), default)).Error);
    }

    [Fact]
    public async Task Roles_holding_more_than_the_caller_are_read_only_to_them()
    {
        using var fixture = await Fixture.CreateAsync();
        var ownerCodes = await new UserRoleRepository(fixture.Db).ListPermissionCodesByUserIdAsync(fixture.Owner.Id, fixture.Bikes.Id);
        var owner = fixture.Roles(fixture.Actor(fixture.Owner, fixture.Bikes, [.. ownerCodes]));
        var chat = await fixture.PermissionId(Permissions.Agent.Chat);
        var fleet = (await owner.CreateAsync(new CreateRoleRequest("Fleet lead", null,
            [chat, await fixture.PermissionId(Permissions.Agent.Create)]), default)).Value!;
        var desk = (await owner.CreateAsync(new CreateRoleRequest("Front desk", null, [chat]), default)).Value!;

        var helper = fixture.Roles(fixture.Actor(fixture.Member, fixture.Bikes, Permissions.Role.View, Permissions.Role.Update,
            Permissions.Role.Assign, Permissions.Role.Deactivate, Permissions.Agent.Chat));
        Assert.Equal(RoleErrors.HigherAuthority,
            (await helper.SetPermissionsAsync(fleet.Id, new SetRolePermissionsRequest([chat]), default)).Error);
        Assert.Equal(RoleErrors.HigherAuthority,
            (await helper.UpdateAsync(fleet.Id, new UpdateRoleRequest("Renamed", null), default)).Error);
        Assert.Equal(RoleErrors.HigherAuthority, (await helper.SetActiveAsync(fleet.Id, false, default)).Error);
        var listed = (await helper.GetRolesAsync(new PageQuery { Page = 1, PageSize = 100 }, default)).Data;
        Assert.False(listed.Single(role => role.Id == fleet.Id).IsEditable);
        Assert.True(listed.Single(role => role.Id == desk.Id).IsEditable);
        Assert.True((await helper.SetPermissionsAsync(desk.Id, new SetRolePermissionsRequest([chat]), default)).IsSuccess);
    }

    [Fact]
    public async Task Removing_someone_from_the_workspace_also_takes_them_out_of_its_departments()
    {
        using var fixture = await Fixture.CreateAsync();
        var repairs = new DepartmentEntity { TenantId = fixture.Bikes.Id, Name = "Repairs" };
        fixture.Db.Add(repairs);
        fixture.Db.Add(new DepartmentMemberEntity { DepartmentId = repairs.Id, UserId = fixture.Member.Id, TenantId = fixture.Bikes.Id });
        await fixture.Db.SaveChangesAsync();
        var access = new UserRoleRepository(fixture.Db);
        var owner = fixture.Actor(fixture.Owner, fixture.Bikes,
            [.. await access.ListPermissionCodesByUserIdAsync(fixture.Owner.Id, fixture.Bikes.Id)]);
        var users = new UserManagementService(new UserRepository(fixture.Db, []), new SavingUnitOfWork(fixture.Db), access,
            new TenantUserRepository(fixture.Db), new AuthorityGuard(owner, access), new DepartmentRepository(fixture.Db));

        Assert.True((await users.RemoveFromTenantAsync(fixture.Bikes.Id, fixture.Member.Id, fixture.Owner.Id, default)).IsSuccess);
        Assert.False(await fixture.Db.Set<DepartmentMemberEntity>().AnyAsync(member => member.UserId == fixture.Member.Id));
    }

    // Bike rental sample: Owner owns Bikes and is Member of Scooters; Member is Member of Bikes; PlatformAdmin holds
    // SuperAdmin and is Member of Scooters; Outsider belongs nowhere.
    private sealed class Fixture : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create(ignoreTransactions: true);
        public TenantEntity Bikes { get; } = new() { Name = "Bikes", Slug = "bikes", IsActive = true };
        public TenantEntity Scooters { get; } = new() { Name = "Scooters", Slug = "scooters", IsActive = true };
        public UserEntity Owner { get; } = Person("owner@bikerental.example");
        public UserEntity Member { get; } = Person("member@bikerental.example");
        public UserEntity PlatformAdmin { get; } = Person("platform@bikerental.example");
        public UserEntity Outsider { get; } = Person("outsider@bikerental.example");
        public TenantUserEntity OwnerInBikes { get; private set; } = null!;

        public static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture();
            var db = fixture.Db;
            db.Database.EnsureCreated();
            db.AddRange(fixture.Bikes, fixture.Scooters, fixture.Owner, fixture.Member, fixture.PlatformAdmin, fixture.Outsider);
            fixture.OwnerInBikes = fixture.Join(fixture.Owner, fixture.Bikes, DefaultRoles.OwnerId);
            fixture.Join(fixture.Owner, fixture.Scooters, DefaultRoles.MemberId);
            fixture.Join(fixture.Member, fixture.Bikes, DefaultRoles.MemberId);
            fixture.Join(fixture.PlatformAdmin, fixture.Scooters, DefaultRoles.MemberId);
            db.Add(new UserRoleEntity { UserId = fixture.PlatformAdmin.Id, RoleId = DefaultRoles.SuperAdminId });
            await db.SaveChangesAsync();
            return fixture;
        }

        public TestCurrentUser Actor(UserEntity user, TenantEntity? tenant, params string[] permissions) => new()
        {
            UserId = user.Id,
            TenantId = tenant?.Id,
            Permissions = user == PlatformAdmin
                ? [.. permissions, .. RolePermissionCodes(DefaultRoles.SuperAdminId)]
                : permissions
        };

        public RoleService Roles(ICurrentUser actor) => new(new RoleRepository(Db), new RolePermissionRepository(Db),
            new PermissionRepository(Db), new SavingUnitOfWork(Db), new UserRoleRepository(Db), actor);

        public UserRoleManagementService Assignments(ICurrentUser actor) => new(new UserRoleRepository(Db),
            new UserRepository(Db, []), new RoleRepository(Db), new TenantUserRepository(Db), actor, new SavingUnitOfWork(Db));

        public Task<int> PermissionId(string code) => Db.Permission.Where(row => row.Code == code).Select(row => row.Id).SingleAsync();

        public void Dispose() => Db.Dispose();

        private string[] RolePermissionCodes(int roleId) => Db.RolePermission.Where(grant => grant.RoleId == roleId)
            .Select(grant => grant.Permission.Code).ToArray();

        private TenantUserEntity Join(UserEntity user, TenantEntity tenant, int roleId)
        {
            var membership = new TenantUserEntity { TenantId = tenant.Id, UserId = user.Id, Status = TenantUserStatus.Active };
            membership.GrantRole(roleId);
            Db.Add(membership);
            return membership;
        }

        private static UserEntity Person(string email) => new() { Email = email, IsActive = true, IsVerified = true };
    }
}

/// <summary>Saves to the test database; the authorization transaction is a no-op (the in-memory provider has none).</summary>
internal sealed class SavingUnitOfWork(CoreDbContext db) : Lumora.Core.Domain.Interfaces.IUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => db.SaveChangesAsync(cancellationToken);

    public Task<Lumora.Core.Domain.Interfaces.IUnitOfWorkTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<Lumora.Core.Domain.Interfaces.IUnitOfWorkTransaction>(new ManagementLifecycleTests.AuthorizationTransaction([]));

    public Task<Lumora.Core.Domain.Interfaces.IUnitOfWorkTransaction> BeginAuthorizationChangeAsync(CancellationToken cancellationToken = default) =>
        BeginTransactionAsync(cancellationToken);
}

/// <summary>A signed-in person for service tests: their tenant and the permissions their token carries.</summary>
internal sealed class TestCurrentUser : ICurrentUser
{
    public Guid? UserId { get; init; } = Guid.NewGuid();
    public Guid? TenantId { get; init; }
    public IReadOnlyCollection<string> Permissions { get; init; } = [];
    public bool IsAuthenticated => UserId.HasValue;
    public string? Email => null;
    public CurrentUserDescriptor Current => new(IsAuthenticated, UserId?.ToString(), TenantId?.ToString(), Email, Permissions);
}
