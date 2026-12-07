using Lumora.Core.Infrastructure.Persistence;
using System.Text.Json;
using System.Data.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using static Lumora.Core.Tests.ManagementLifecycleTests;

namespace Lumora.Core.Tests;

public sealed class RoleLifecycleTests
{
    [Fact]
    public async Task Effective_access_queries_translate_with_postgresql_without_opening_a_database_connection()
    {
        using var db = new CoreTestDbContext(new DbContextOptionsBuilder<CoreTestDbContext>()
            .UseNpgsql("Host=localhost;Database=translation_test;Username=translation_test")
            .AddInterceptors(new BlockConnectionInterceptor()).Options);
        var repository = new UserRoleRepository(db);
        await Assert.ThrowsAsync<ConnectionBlockedException>(() => repository.HasActiveAdministratorAsync(null));
        await Assert.ThrowsAsync<ConnectionBlockedException>(() => repository.HasActiveAdministratorAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<ConnectionBlockedException>(() => repository.ListPermissionCodesByUserIdAsync(Guid.NewGuid(), Guid.NewGuid()));
        await Assert.ThrowsAsync<ConnectionBlockedException>(() => repository.ListRoleNamesByUserIdAsync(Guid.NewGuid(), Guid.NewGuid()));
    }

    [Theory]
    [InlineData(DefaultRoles.SuperAdminId, false, true, true)]
    [InlineData(DefaultRoles.MemberId, false, true, true)]
    [InlineData(DefaultRoles.SuperAdminId, false, false, false)]
    [InlineData(DefaultRoles.SuperAdminId, true, false, true)]
    public async Task Built_in_roles_can_change_status_but_last_administrator_cannot_be_removed(
        int id, bool active, bool remainingAdministrator, bool succeeds)
    {
        var role = new RoleEntity
        {
            Id = id,
            IsActive = !active,
            Scope = id == DefaultRoles.SuperAdminId ? PermissionScope.Platform : PermissionScope.Tenant
        };
        var calls = new List<string>();
        var roles = Stub<IRoleRepository>((method, _) => method.Name switch
        {
            nameof(IRoleRepository.GetByIntIdAsync) => Task.FromResult<RoleEntity?>(role),
            nameof(IRoleRepository.Update) => null,
            _ => throw new InvalidOperationException(method.Name)
        });
        var service = RoleService(roles, Saving(calls), Recoverable(remainingAdministrator));
        var result = await service.SetActiveAsync(id, active, default);
        Assert.Equal(succeeds, result.IsSuccess);
        Assert.Equal(active, role.IsActive);
        Assert.Contains("begin", calls);
        Assert.Contains("save", calls);
        Assert.Equal(succeeds, calls.Contains("commit"));
        Assert.Equal("dispose", calls[^1]);
        if (!succeeds) Assert.Equal(RoleErrors.LastAdministrator, result.Error);
    }

    [Fact]
    public async Task Removing_last_administrative_grant_cannot_commit()
    {
        var calls = new List<string>();
        var userRoles = Stub<IUserRoleRepository>((method, _) =>
        {
            if (method.Name == nameof(IUserRoleRepository.DeleteRawSqlAsync))
            {
                calls.Add("delete");
                return Task.FromResult(1);
            }
            if (method.Name == nameof(IUserRoleRepository.HasActiveAdministratorAsync))
            {
                calls.Add("guard");
                return Task.FromResult(false);
            }
            // The authority check (2026-12-06): neither the role nor the person holds more than the caller.
            if (method.Name is nameof(IUserRoleRepository.ListRolePermissionCodesAsync)
                or nameof(IUserRoleRepository.ListPermissionCodesByUserIdAsync))
                return Task.FromResult(new List<string>());
            throw new InvalidOperationException(method.Name);
        });
        var service = new UserRoleManagementService(userRoles,
            Stub<IUserRepository>((_, _) => throw new InvalidOperationException()),
            Stub<IRoleRepository>((_, _) => Task.FromResult<RoleEntity?>(
                new RoleEntity { Id = DefaultRoles.SuperAdminId, Scope = PermissionScope.Platform })),
            Members(), PlatformManager, Saving(calls));
        Assert.Equal(RoleErrors.LastAdministrator,
            (await service.RemoveAsync(Guid.NewGuid(), DefaultRoles.SuperAdminId, default)).Error);
        Assert.Equal(["begin", "delete", "guard", "dispose"], calls);
    }

    [Fact]
    public async Task Removing_last_recovery_permissions_cannot_commit()
    {
        var calls = new List<string>();
        var role = new RoleEntity { Id = DefaultRoles.SuperAdminId, Scope = PermissionScope.Platform };
        var service = new RoleService(
            Stub<IRoleRepository>((_, _) => Task.FromResult<RoleEntity?>(role)),
            Stub<IRolePermissionRepository>((_, _) => Task.FromResult(new List<RolePermissionEntity>())),
            Stub<IPermissionRepository>((_, _) => Task.FromResult(new List<PermissionEntity>())),
            Saving(calls), Recoverable(false), PlatformManager);
        Assert.Equal(RoleErrors.LastAdministrator,
            (await service.SetPermissionsAsync(role.Id, new SetRolePermissionsRequest([]), default)).Error);
        Assert.Equal(["begin", "save", "dispose"], calls);
    }

    [Fact]
    public async Task Suspending_the_last_person_who_can_manage_roles_here_cannot_commit()
    {
        var calls = new List<string>();
        var tenantId = Guid.NewGuid();
        var user = new UserEntity { IsActive = true, IsVerified = true };
        var membership = new TenantUserEntity { TenantId = tenantId, UserId = user.Id, User = user, Status = TenantUserStatus.Active };
        var service = new UserManagementService(Stub<IUserRepository>((method, _) => throw new InvalidOperationException(method.Name)),
            Saving(calls), Recoverable(false), Members(membership));
        Assert.Equal(RoleErrors.LastAdministrator,
            (await service.SetActiveAsync(tenantId, user.Id, Guid.NewGuid(), false, default)).Error);
        Assert.Equal(["begin", "save", "dispose"], calls);
    }

    [Fact]
    public async Task Disabled_roles_stop_granting_permissions_but_assignments_and_configuration_survive_reactivation()
    {
        using var db = CreateDb();
        var user = new UserEntity { Email = "admin@example.test", IsActive = true, IsVerified = true };
        db.Add(user);
        db.Add(new UserRoleEntity { UserId = user.Id, RoleId = DefaultRoles.SuperAdminId });
        await db.SaveChangesAsync();
        var repository = new UserRoleRepository(db);
        var original = await repository.ListPermissionCodesByUserIdAsync(user.Id, null);
        Assert.Contains(Permissions.Role.ManagePlatformRoles, original);
        Assert.DoesNotContain(Permissions.Role.Activate, original);
        Assert.True(await repository.HasActiveAdministratorAsync(null));

        var role = await db.Role.AsTracking().SingleAsync(role => role.Id == DefaultRoles.SuperAdminId);
        role.IsActive = false;
        await db.SaveChangesAsync();
        Assert.Empty(await repository.ListPermissionCodesByUserIdAsync(user.Id, null));
        Assert.Empty(await repository.ListRoleNamesByUserIdAsync(user.Id, null));
        Assert.False(await repository.HasActiveAdministratorAsync(null));
        Assert.Equal(1, await db.UserRole.CountAsync(assignment => assignment.UserId == user.Id));
        Assert.NotEmpty(await db.RolePermission.Where(grant => grant.RoleId == role.Id).ToListAsync());

        role.IsActive = true;
        await db.SaveChangesAsync();
        Assert.Equal(original, await repository.ListPermissionCodesByUserIdAsync(user.Id, null));
        Assert.True(await repository.HasActiveAdministratorAsync(null));
    }

    [Fact]
    public async Task Recovery_administrator_is_one_active_verified_member_of_the_tenant_with_every_recovery_permission()
    {
        using var db = CreateDb();
        var tenant = new TenantEntity { Name = "Bike rental", Slug = "bike-rental", IsActive = true };
        var first = new UserEntity { Email = "first@example.test", IsActive = true, IsVerified = true };
        var second = new UserEntity { Email = "second@example.test", IsActive = true, IsVerified = true };
        var firstMember = new TenantUserEntity { TenantId = tenant.Id, UserId = first.Id, Status = TenantUserStatus.Active };
        var secondMember = new TenantUserEntity { TenantId = tenant.Id, UserId = second.Id, Status = TenantUserStatus.Active };
        db.AddRange(tenant, first, second, firstMember, secondMember);
        db.AddRange(
            new RoleEntity { Id = 101, Name = "Role recovery", IsActive = true, TenantId = tenant.Id },
            new RoleEntity { Id = 102, Name = "Account recovery", IsActive = true, TenantId = tenant.Id });
        foreach (var permissionId in new[] { 14, 18 })
            db.Add(new RolePermissionEntity { RoleId = 101, PermissionId = permissionId });
        db.Add(new RolePermissionEntity { RoleId = 102, PermissionId = 12 });
        db.Add(new TenantUserRoleEntity { TenantUserId = firstMember.Id, RoleId = 101 });
        db.Add(new TenantUserRoleEntity { TenantUserId = secondMember.Id, RoleId = 102 });
        await db.SaveChangesAsync();
        var repository = new UserRoleRepository(db);
        Assert.False(await repository.HasActiveAdministratorAsync(tenant.Id));
        db.Add(new TenantUserRoleEntity { TenantUserId = firstMember.Id, RoleId = 102 });
        await db.SaveChangesAsync();
        Assert.True(await repository.HasActiveAdministratorAsync(tenant.Id));
        Assert.False(await repository.HasActiveAdministratorAsync(Guid.NewGuid()));
        firstMember.Status = TenantUserStatus.Suspended;
        db.Update(firstMember);
        await db.SaveChangesAsync();
        Assert.False(await repository.HasActiveAdministratorAsync(tenant.Id));
        firstMember.Status = TenantUserStatus.Active;
        first.IsVerified = false;
        db.UpdateRange(firstMember, first);
        await db.SaveChangesAsync();
        Assert.False(await repository.HasActiveAdministratorAsync(tenant.Id));
    }

    private static readonly TestCurrentUser PlatformManager = new() { Permissions = [Permissions.Role.ManagePlatformRoles] };

    private static RoleService RoleService(IRoleRepository roles, IUnitOfWork unitOfWork, IUserRoleRepository userRoles) =>
        new(roles, Stub<IRolePermissionRepository>((_, _) => throw new InvalidOperationException()),
            Stub<IPermissionRepository>((_, _) => throw new InvalidOperationException()), unitOfWork, userRoles, PlatformManager);

    private static TestDb CreateDb()
    {
        var db = new TestDb(new DbContextOptionsBuilder<CoreTestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Database.EnsureCreated();
        return db;
    }

    private sealed class TestDb(DbContextOptions<CoreTestDbContext> options) : CoreTestDbContext(options)
    {
        protected override void ConfigureConventions(ModelConfigurationBuilder builder) =>
            builder.Properties<JsonDocument>().HaveConversion<JsonDocumentConverter>();
    }

    private sealed class JsonDocumentConverter() : ValueConverter<JsonDocument, string>(
        value => value.RootElement.GetRawText(),
        value => JsonDocument.Parse(value, new JsonDocumentOptions()));

    private sealed class ConnectionBlockedException : Exception;

    private sealed class BlockConnectionInterceptor : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
            CancellationToken cancellationToken = default) => throw new ConnectionBlockedException();
    }
}
