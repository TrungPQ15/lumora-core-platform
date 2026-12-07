using Lumora.Core.Application.Services;
using Lumora.Core.Application.Errors;
using System.Reflection;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Departments;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Repositories;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class DepartmentServiceTests
{
    [Fact]
    public async Task Departments_nest_with_names_unique_among_siblings_and_never_under_themselves()
    {
        using var fixture = new Fixture();
        var sales = (await fixture.Service.CreateAsync(fixture.TenantId, new("Sales", null, null), default)).Value!;
        var north = (await fixture.Service.CreateAsync(fixture.TenantId, new(" Sales North ", "Hanoi stores", sales.Id), default)).Value!;
        var repairs = (await fixture.Service.CreateAsync(fixture.TenantId, new("Repairs", null, null), default)).Value!;

        Assert.Equal("Sales North", north.Name);
        Assert.Equal(sales.Id, north.ParentId);
        Assert.Equal(DepartmentErrors.DuplicateName, (await fixture.Service.CreateAsync(fixture.TenantId, new("sales", null, null), default)).Error);
        // The same name is fine under another parent.
        Assert.True((await fixture.Service.CreateAsync(fixture.TenantId, new("Sales North", null, repairs.Id), default)).IsSuccess);
        Assert.Equal(DepartmentErrors.Cycle, (await fixture.Service.UpdateAsync(fixture.TenantId, sales.Id, new("Sales", null, north.Id), default)).Error);
        Assert.Equal(DepartmentErrors.Cycle, (await fixture.Service.UpdateAsync(fixture.TenantId, sales.Id, new("Sales", null, sales.Id), default)).Error);
        Assert.Equal(DepartmentErrors.ParentNotFound, (await fixture.Service.CreateAsync(fixture.TenantId, new("X", null, Guid.NewGuid()), default)).Error);
        Assert.Equal(DepartmentErrors.InvalidName, (await fixture.Service.CreateAsync(fixture.TenantId, new("  ", null, null), default)).Error);
        // Another tenant's department is not a parent here, and the list is per tenant.
        var other = await fixture.Service.CreateAsync(Guid.NewGuid(), new("Elsewhere", null, null), default);
        Assert.Equal(DepartmentErrors.ParentNotFound, (await fixture.Service.CreateAsync(fixture.TenantId, new("X", null, other.Value!.Id), default)).Error);
        Assert.Equal(4, (await fixture.Service.ListAsync(fixture.TenantId, default)).Count);

        var moved = await fixture.Service.UpdateAsync(fixture.TenantId, north.Id, new("Sales North", null, null), default);
        Assert.Null(moved.Value!.ParentId);
        Assert.True((await fixture.Service.DeleteAsync(fixture.TenantId, sales.Id, default)).IsSuccess);
        Assert.Equal(DepartmentErrors.HasChildren, (await fixture.Service.DeleteAsync(fixture.TenantId, repairs.Id, default)).Error);
    }

    [Fact]
    public async Task Many_active_members_are_added_at_once_searched_paged_and_removed()
    {
        using var fixture = new Fixture();
        var lan = fixture.AddUser("lan.tran@example.test", "Lan", TenantUserStatus.Active);
        var minh = fixture.AddUser("minh.le@example.test", "Minh", TenantUserStatus.Active);
        var invited = fixture.AddUser("pending@example.test", "Pending", TenantUserStatus.Invited);
        await fixture.Db.SaveChangesAsync();
        var support = (await fixture.Service.CreateAsync(fixture.TenantId, new("Support", null, null), default)).Value!;
        var shop = (await fixture.Service.CreateAsync(fixture.TenantId, new("Shop", null, null), default)).Value!;

        var candidates = (await fixture.Service.ListCandidatesAsync(fixture.TenantId, support.Id, null, false, default)).Value!;
        Assert.Equal(["Lan", "Minh"], candidates.Select(candidate => candidate.FirstName));
        Assert.Equal(DepartmentErrors.InvalidMembers, (await fixture.Service.AddMembersAsync(fixture.TenantId, support.Id, new([lan.Id, invited.Id]), default)).Error);
        var added = await fixture.Service.AddMembersAsync(fixture.TenantId, support.Id, new([lan.Id, minh.Id, lan.Id]), default);
        Assert.Equal(new AddDepartmentMembersResponse(2, 0), added.Value);
        Assert.Equal(new AddDepartmentMembersResponse(0, 1), (await fixture.Service.AddMembersAsync(fixture.TenantId, support.Id, new([minh.Id]), default)).Value);
        // A person is in one department: people elsewhere are not offered, and adding them needs a transfer.
        Assert.Empty((await fixture.Service.ListCandidatesAsync(fixture.TenantId, shop.Id, null, false, default)).Value!);
        var elsewhere = (await fixture.Service.ListCandidatesAsync(fixture.TenantId, shop.Id, null, true, default)).Value!;
        Assert.Equal(["Support", "Support"], elsewhere.Select(candidate => candidate.CurrentDepartment));
        Assert.Equal(DepartmentErrors.InAnotherDepartment, (await fixture.Service.AddMembersAsync(fixture.TenantId, shop.Id, new([lan.Id]), default)).Error);
        Assert.Equal(new AddDepartmentMembersResponse(0, 0, 1),
            (await fixture.Service.AddMembersAsync(fixture.TenantId, shop.Id, new([lan.Id], MoveFromOtherDepartments: true), default)).Value);
        Assert.True((await fixture.Service.TransferMemberAsync(fixture.TenantId, shop.Id, lan.Id, new(support.Id), default)).IsSuccess);
        Assert.Equal(DepartmentErrors.SameDepartment, (await fixture.Service.TransferMemberAsync(fixture.TenantId, support.Id, lan.Id, new(support.Id), default)).Error);
        Assert.Equal(DepartmentErrors.MemberNotFound, (await fixture.Service.TransferMemberAsync(fixture.TenantId, shop.Id, lan.Id, new(support.Id), default)).Error);
        Assert.True((await fixture.Service.TransferMemberAsync(fixture.TenantId, support.Id, lan.Id, new(shop.Id), default)).IsSuccess);
        Assert.Equal(1, fixture.Db.Set<DepartmentMemberEntity>().Count(member => member.UserId == lan.Id));
        await fixture.Service.TransferMemberAsync(fixture.TenantId, shop.Id, lan.Id, new(support.Id), default);

        Assert.Empty((await fixture.Service.ListCandidatesAsync(fixture.TenantId, support.Id, null, false, default)).Value!);
        var page = (await fixture.Service.ListMembersAsync(fixture.TenantId, support.Id, new() { PageSize = 1 }, default)).Value!;
        Assert.Equal(2, page.TotalItems);
        Assert.Equal(2, page.TotalPages);
        Assert.Single(page.Data);
        var searched = (await fixture.Service.ListMembersAsync(fixture.TenantId, support.Id, new() { SearchTerm = "MINH" }, default)).Value!;
        Assert.Equal("minh.le@example.test", Assert.Single(searched.Data).Email);
        Assert.Equal([2, 0], (await fixture.Service.ListAsync(fixture.TenantId, default)).OrderBy(item => item.Name)
            .Reverse().Select(item => item.MemberCount));

        Assert.True((await fixture.Service.RemoveMemberAsync(fixture.TenantId, support.Id, lan.Id, default)).IsSuccess);
        Assert.Equal(DepartmentErrors.MemberNotFound, (await fixture.Service.RemoveMemberAsync(fixture.TenantId, support.Id, lan.Id, default)).Error);
        Assert.True((await fixture.Service.DeleteAsync(fixture.TenantId, shop.Id, default)).IsSuccess);
        Assert.Equal(1, fixture.Db.Set<DepartmentMemberEntity>().Count());
    }

    [Fact]
    public async Task People_lists_get_each_users_department_paths_joined_with_dots()
    {
        using var fixture = new Fixture();
        var lan = fixture.AddUser("lan.tran@example.test", "Lan", TenantUserStatus.Active);
        var minh = fixture.AddUser("minh.le@example.test", "Minh", TenantUserStatus.Active);
        var loner = fixture.AddUser("solo@example.test", "Solo", TenantUserStatus.Active);
        await fixture.Db.SaveChangesAsync();
        var lhmc = (await fixture.Service.CreateAsync(fixture.TenantId, new("LHMC", null, null), default)).Value!;
        var lho = (await fixture.Service.CreateAsync(fixture.TenantId, new("LHO", null, lhmc.Id), default)).Value!;
        var repairs = (await fixture.Service.CreateAsync(fixture.TenantId, new("Repairs", null, null), default)).Value!;
        await fixture.Service.AddMembersAsync(fixture.TenantId, lho.Id, new([lan.Id]), default);
        await fixture.Service.AddMembersAsync(fixture.TenantId, lhmc.Id, new([minh.Id]), default);
        Assert.NotNull(repairs);

        var paths = (await fixture.Service.GetUserPathsAsync(fixture.TenantId, [lan.Id, minh.Id, loner.Id], default)).Value!;

        Assert.Equal(["LHMC.LHO"], paths[lan.Id]);
        Assert.Equal(["LHMC"], paths[minh.Id]);
        Assert.False(paths.ContainsKey(loner.Id));
        // Another tenant sees nothing, and very long requests are refused.
        Assert.Empty((await fixture.Service.GetUserPathsAsync(Guid.NewGuid(), [lan.Id], default)).Value!);
        Assert.Equal(DepartmentErrors.TooManyUsers, (await fixture.Service.GetUserPathsAsync(fixture.TenantId,
            Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToArray(), default)).Error);
    }

    // 2026-12-06: a department opens what is shared with it (agents, packs, support requests).
    [Fact]
    public async Task Nobody_adds_themselves_unless_Owner_or_moves_someone_above_them()
    {
        using var fixture = new Fixture();
        var me = fixture.AddUser("me@example.test", "Me", TenantUserStatus.Active);
        var boss = fixture.AddUser("boss@example.test", "Boss", TenantUserStatus.Active);
        var peer = fixture.AddUser("peer@example.test", "Peer", TenantUserStatus.Active);
        await fixture.Db.SaveChangesAsync();
        var finance = (await fixture.Service.CreateAsync(fixture.TenantId, new("Finance", null, null), default)).Value!;
        var ops = (await fixture.Service.CreateAsync(fixture.TenantId, new("Operations", null, null), default)).Value!;
        await fixture.Service.AddMembersAsync(fixture.TenantId, finance.Id, new([boss.Id]), default);

        var isOwner = false;
        var guard = Stub<IAuthorityGuard>((method, args) => method.Name switch
        {
            nameof(IAuthorityGuard.CoversUserAsync) => Task.FromResult((Guid)args![0]! != boss.Id),
            nameof(IAuthorityGuard.HoldsRoleAsync) => Task.FromResult(isOwner),
            _ => throw new NotSupportedException(method.Name)
        });
        var service = new DepartmentService(new DepartmentRepository(fixture.Db), new UnitOfWork(fixture.Db),
            Stub<ICurrentUser>((method, _) => method.Name == "get_UserId" ? me.Id : null), guard);

        Assert.Equal(DepartmentErrors.SelfJoin, (await service.AddMembersAsync(fixture.TenantId, finance.Id, new([me.Id]), default)).Error);
        Assert.Equal(RoleErrors.HigherAuthority,
            (await service.TransferMemberAsync(fixture.TenantId, finance.Id, boss.Id, new(ops.Id), default)).Error);
        Assert.Equal(RoleErrors.HigherAuthority, (await service.RemoveMemberAsync(fixture.TenantId, finance.Id, boss.Id, default)).Error);
        Assert.True((await service.AddMembersAsync(fixture.TenantId, ops.Id, new([peer.Id]), default)).IsSuccess);

        isOwner = true;
        Assert.True((await service.AddMembersAsync(fixture.TenantId, ops.Id, new([me.Id]), default)).IsSuccess);
        isOwner = false;
        // leaving needs nobody's permission
        Assert.True((await service.RemoveMemberAsync(fixture.TenantId, ops.Id, me.Id, default)).IsSuccess);
        Assert.Equal(boss.Id, fixture.Db.Set<DepartmentMemberEntity>().Single(member => member.DepartmentId == finance.Id).UserId);
    }

    // 2026-12-07: every committed department change lands in the audit log; a refused change writes nothing.
    [Fact]
    public async Task Department_changes_are_audited()
    {
        using var fixture = new Fixture();
        var lan = fixture.AddUser("lan@example.test", "Lan", TenantUserStatus.Active);
        await fixture.Db.SaveChangesAsync();
        var actions = new List<(string Action, string EntityType, Guid? EntityId)>();
        var auditor = Stub<IAdminActionAuditor>((method, args) => method.Name switch
        {
            "get_CanAudit" => true,
            nameof(IAdminActionAuditor.RecordAsync) => Record(args!),
            _ => throw new NotSupportedException(method.Name)
        });
        Task Record(object?[] args)
        {
            actions.Add(((string)args[0]!, (string)args[1]!, (Guid?)args[2]));
            return Task.CompletedTask;
        }
        var service = new DepartmentService(new DepartmentRepository(fixture.Db), new UnitOfWork(fixture.Db),
            Stub<ICurrentUser>((method, _) => method.Name == "get_UserId" ? Guid.NewGuid() : null), auditor: auditor);

        var sales = (await service.CreateAsync(fixture.TenantId, new("Sales", null, null), default)).Value!;
        var repairs = (await service.CreateAsync(fixture.TenantId, new("Repairs", null, null), default)).Value!;
        await service.UpdateAsync(fixture.TenantId, sales.Id, new("Sales North", "Bikes", null), default);
        await service.AddMembersAsync(fixture.TenantId, sales.Id, new([lan.Id]), default);
        await service.TransferMemberAsync(fixture.TenantId, sales.Id, lan.Id, new(repairs.Id), default);
        await service.RemoveMemberAsync(fixture.TenantId, repairs.Id, lan.Id, default);
        Assert.False((await service.CreateAsync(fixture.TenantId, new("", null, null), default)).IsSuccess);
        await service.DeleteAsync(fixture.TenantId, sales.Id, default);

        (string, string, Guid?)[] expected =
        [
            (AuditActions.DepartmentCreated, AuditEntityTypes.Department, sales.Id),
            (AuditActions.DepartmentCreated, AuditEntityTypes.Department, repairs.Id),
            (AuditActions.DepartmentUpdated, AuditEntityTypes.Department, sales.Id),
            (AuditActions.DepartmentMemberAdded, AuditEntityTypes.DepartmentMember, sales.Id),
            (AuditActions.DepartmentMemberMoved, AuditEntityTypes.DepartmentMember, repairs.Id),
            (AuditActions.DepartmentMemberRemoved, AuditEntityTypes.DepartmentMember, repairs.Id),
            (AuditActions.DepartmentDeleted, AuditEntityTypes.Department, sales.Id)
        ];
        Assert.Equal(expected, actions.ToArray());
    }

    private sealed class Fixture : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create();
        public Guid TenantId { get; } = Guid.NewGuid();
        public DepartmentService Service { get; }

        public Fixture()
        {
            Db.Add(new TenantEntity { Id = TenantId, Name = "Bike rental", Slug = $"bike-{TenantId:N}", AccessMode = TenantAccessMode.Private });
            Db.SaveChanges();
            Service = new DepartmentService(new DepartmentRepository(Db), new UnitOfWork(Db),
                Stub<ICurrentUser>((method, _) => method.Name == "get_UserId" ? Guid.NewGuid() : null));
        }

        public UserEntity AddUser(string email, string firstName, TenantUserStatus status)
        {
            var user = new UserEntity { Email = email, FirstName = firstName, LastName = null };
            Db.Add(user);
            Db.Add(new TenantUserEntity { TenantId = TenantId, UserId = user.Id, Status = status });
            return user;
        }

        public void Dispose() => Db.Dispose();
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, BankTransferServiceTests.Handler>();
        ((BankTransferServiceTests.Handler)(object)proxy).InvokeHandler = handler;
        return proxy;
    }
}
