using System.Reflection;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Infrastructure.Repositories;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class AgentAccessTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid AgentId = Guid.NewGuid();
    private static readonly Guid CreatorId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly string[] ChatOnly = [Permissions.Agent.Chat];

    private static AgentAccessSubject Subject(AgentVisibility visibility) => new(AgentId, visibility, CreatorId);

    [Theory]
    [InlineData(AgentVisibility.Public, null, true)]
    [InlineData(AgentVisibility.Private, null, false)]
    [InlineData(AgentVisibility.Private, AgentMemberRole.Use, true)]
    public void Chat_requires_public_agent_or_an_agent_role(
        AgentVisibility visibility, AgentMemberRole? role, bool expected) =>
        Assert.Equal(expected, AgentAccessPolicy.IsSatisfied(
            AgentAccessRequirement.Chat, Subject(visibility), UserId, Perm(role), ChatOnly));

    [Fact]
    public void Administrators_cannot_chat_with_private_agents_without_a_role_but_can_manage_them()
    {
        string[] admin = [Permissions.Agent.Chat, Permissions.Agent.View, Permissions.Agent.Update, Permissions.Agent.Delete];
        var agent = Subject(AgentVisibility.Private);

        Assert.False(AgentAccessPolicy.IsSatisfied(AgentAccessRequirement.Chat, agent, UserId, AgentPermission.None, admin));
        Assert.True(AgentAccessPolicy.IsSatisfied(AgentAccessRequirement.Update, agent, UserId, AgentPermission.None, admin));
        Assert.True(AgentAccessPolicy.IsSatisfied(AgentAccessRequirement.Delete, agent, UserId, AgentPermission.None, admin));
        Assert.True(AgentAccessPolicy.IsSatisfied(AgentAccessRequirement.ManageMembers, agent, UserId, AgentPermission.None, admin));
        Assert.True(AgentAccessPolicy.CanSee(agent, UserId, AgentPermission.None, admin));
    }

    [Theory]
    [InlineData(AgentMemberRole.Use, false, false, false)]
    [InlineData(AgentMemberRole.Manage, true, false, false)]
    [InlineData(AgentMemberRole.Owner, true, true, true)]
    public void Agent_role_decides_management_rights(
        AgentMemberRole role, bool canManage, bool canDelete, bool canManageMembers)
    {
        var agent = Subject(AgentVisibility.Private);
        foreach (var requirement in new[]
        {
            AgentAccessRequirement.View, AgentAccessRequirement.Update, AgentAccessRequirement.Provision,
            AgentAccessRequirement.Publish, AgentAccessRequirement.Archive, AgentAccessRequirement.Restore,
            AgentAccessRequirement.ManageKnowledge, AgentAccessRequirement.ViewMembers
        })
        {
            Assert.Equal(canManage, AgentAccessPolicy.IsSatisfied(requirement, agent, UserId, Perm(role), ChatOnly));
        }

        Assert.Equal(canDelete, AgentAccessPolicy.IsSatisfied(AgentAccessRequirement.Delete, agent, UserId, Perm(role), ChatOnly));
        Assert.Equal(canManageMembers,
            AgentAccessPolicy.IsSatisfied(AgentAccessRequirement.ManageMembers, agent, UserId, Perm(role), ChatOnly));
        Assert.True(AgentAccessPolicy.IsSatisfied(AgentAccessRequirement.Chat, agent, UserId, Perm(role), ChatOnly));
    }

    private static AgentPermission Perm(AgentMemberRole? role) => role is { } value ? AgentPermissions.FromRole(value) : AgentPermission.None;

    // 2026-11-27: each permission is its own checkbox; one does not bring another (except Use, which every share has).
    [Theory]
    [InlineData(AgentPermission.Publish, AgentAccessRequirement.Publish, AgentAccessRequirement.Update)]
    [InlineData(AgentPermission.Delete, AgentAccessRequirement.Delete, AgentAccessRequirement.ManageMembers)]
    [InlineData(AgentPermission.Share, AgentAccessRequirement.ManageMembers, AgentAccessRequirement.Delete)]
    [InlineData(AgentPermission.Manage, AgentAccessRequirement.ManageKnowledge, AgentAccessRequirement.Publish)]
    public void Each_agent_permission_grants_only_its_own_rights(AgentPermission permission, AgentAccessRequirement allowed,
        AgentAccessRequirement notAllowed)
    {
        var agent = Subject(AgentVisibility.Private);
        var granted = AgentPermission.Use | permission;
        Assert.True(AgentAccessPolicy.IsSatisfied(allowed, agent, UserId, granted, ChatOnly));
        Assert.False(AgentAccessPolicy.IsSatisfied(notAllowed, agent, UserId, granted, ChatOnly));
        Assert.True(AgentAccessPolicy.IsSatisfied(AgentAccessRequirement.ViewMembers, agent, UserId, granted, ChatOnly));
        Assert.False(AgentAccessPolicy.IsSatisfied(AgentAccessRequirement.ViewMembers, agent, UserId, AgentPermission.Use, ChatOnly));
        Assert.Equal(AgentPermissions.Names(granted), AgentAccessPolicy.Describe(agent, UserId, granted, ChatOnly).Permissions);
    }

    [Fact]
    public void Creator_is_the_implicit_owner()
    {
        var access = AgentAccessPolicy.Describe(Subject(AgentVisibility.Private), CreatorId, AgentPermission.None, ChatOnly);

        Assert.Equal(AgentMemberRole.Owner, access.Role);
        Assert.True(access.IsCreator);
        Assert.True(access.CanChat && access.CanManage && access.CanDelete && access.CanManageMembers);
    }

    [Fact]
    public async Task Private_agents_are_hidden_from_outsiders_and_forbidden_to_users_with_too_low_a_role()
    {
        var repository = new FakeMembers(AgentVisibility.Private);
        var service = new AgentAccessService(repository, CurrentUser(ChatOnly));

        Assert.Equal(AgentErrors.NotFound, await service.AuthorizeAsync(
            TenantId, UserId, AgentId, AgentAccessRequirement.Chat, default));

        repository.Members[UserId] = new AgentMemberEntity { UserId = UserId, Permissions = AgentPermissions.FromRole(AgentMemberRole.Use) };
        Assert.Null(await service.AuthorizeAsync(TenantId, UserId, AgentId, AgentAccessRequirement.Chat, default));
        Assert.Equal(AgentAccessErrors.AccessDenied, await service.AuthorizeAsync(
            TenantId, UserId, AgentId, AgentAccessRequirement.Update, default));
        Assert.Equal(AgentErrors.NotFound, await service.AuthorizeAsync(
            TenantId, UserId, Guid.NewGuid(), AgentAccessRequirement.Chat, default));
    }

    // 2026-11-27: permissions are given one by one, and nobody gives one they do not hold.
    [Fact]
    public async Task Permissions_are_given_separately_and_never_beyond_the_givers_own()
    {
        var repository = new FakeMembers(AgentVisibility.Private);
        var service = MemberService(repository, tenantMember: true);
        Assert.True((await service.AddAsync(TenantId, CreatorId, AgentId,
            new AddAgentMemberRequest(UserId, Permissions: [AgentPermissions.ShareName]), default)).IsSuccess);
        Assert.Equal(AgentPermission.Use | AgentPermission.Share, repository.Members[UserId].Permissions);

        // The sharer (Use + Share) can invite with Use and Share, but not give Delete.
        var invitee = Guid.NewGuid();
        Assert.True((await service.AddAsync(TenantId, UserId, AgentId,
            new AddAgentMemberRequest(invitee, Permissions: [AgentPermissions.UseName]), default)).IsSuccess);
        Assert.Equal(AgentAccessErrors.AccessDenied, (await service.UpdateRoleAsync(TenantId, UserId, AgentId, invitee,
            new UpdateAgentMemberRoleRequest(Permissions: [AgentPermissions.DeleteName]), default)).Error);
        var shared = await service.UpdateRoleAsync(TenantId, UserId, AgentId, invitee,
            new UpdateAgentMemberRoleRequest(Permissions: [AgentPermissions.ShareName]), default);
        Assert.Equal([AgentPermissions.UseName, AgentPermissions.ShareName], shared.Value!.Permissions);
        Assert.False((await service.AddAsync(TenantId, CreatorId, AgentId,
            new AddAgentMemberRequest(Guid.NewGuid(), Permissions: ["AGENT_EVERYTHING"]), default)).IsSuccess);
    }

    [Fact]
    public async Task Owner_can_invite_change_and_remove_members()
    {
        var repository = new FakeMembers(AgentVisibility.Private);
        var service = MemberService(repository, tenantMember: true);

        var added = await service.AddAsync(TenantId, CreatorId, AgentId,
            new AddAgentMemberRequest(UserId, AgentMemberRole.Use), default);
        Assert.True(added.IsSuccess);
        Assert.Equal(AgentMemberRole.Use, AgentPermissions.ToRole(repository.Members[UserId].Permissions));
        Assert.Equal(CreatorId, repository.Members[UserId].InvitedByUserId);

        var duplicate = await service.AddAsync(TenantId, CreatorId, AgentId,
            new AddAgentMemberRequest(UserId, AgentMemberRole.Owner), default);
        Assert.Equal(AgentAccessErrors.MemberAlreadyExists, duplicate.Error);

        var changed = await service.UpdateRoleAsync(TenantId, CreatorId, AgentId, UserId,
            new UpdateAgentMemberRoleRequest(AgentMemberRole.Manage), default);
        Assert.True(changed.IsSuccess);
        Assert.Equal(AgentMemberRole.Manage, AgentPermissions.ToRole(repository.Members[UserId].Permissions));

        var listed = await service.ListAsync(TenantId, CreatorId, AgentId, default);
        Assert.Collection(listed.Value!,
            owner => Assert.True(owner.IsCreator && owner.Role == AgentMemberRole.Owner),
            member => Assert.Equal(UserId, member.UserId));

        Assert.True((await service.RemoveAsync(TenantId, CreatorId, AgentId, UserId, default)).IsSuccess);
        Assert.Empty(repository.Members);
    }

    [Fact]
    public async Task Creator_and_non_workspace_users_cannot_be_invited()
    {
        var repository = new FakeMembers(AgentVisibility.Private);
        var service = MemberService(repository, tenantMember: false);

        Assert.Equal(AgentAccessErrors.CreatorIsImplicitOwner, (await service.AddAsync(TenantId, CreatorId, AgentId,
            new AddAgentMemberRequest(CreatorId, AgentMemberRole.Use), default)).Error);
        Assert.Equal(AgentAccessErrors.InviteeNotTenantMember, (await service.AddAsync(TenantId, CreatorId, AgentId,
            new AddAgentMemberRequest(UserId, AgentMemberRole.Use), default)).Error);
        Assert.Equal(AgentAccessErrors.CreatorIsImplicitOwner,
            (await service.RemoveAsync(TenantId, CreatorId, AgentId, CreatorId, default)).Error);
        Assert.Empty(repository.Members);
    }

    [Fact]
    public async Task Managers_cannot_manage_members_but_any_member_can_leave()
    {
        var otherId = Guid.NewGuid();
        var repository = new FakeMembers(AgentVisibility.Private);
        repository.Members[UserId] = new AgentMemberEntity { UserId = UserId, Permissions = AgentPermissions.FromRole(AgentMemberRole.Manage) };
        repository.Members[otherId] = new AgentMemberEntity { UserId = otherId, Permissions = AgentPermissions.FromRole(AgentMemberRole.Use) };
        var service = MemberService(repository, tenantMember: true);

        Assert.True((await service.ListAsync(TenantId, UserId, AgentId, default)).IsSuccess);
        Assert.Equal(AgentAccessErrors.AccessDenied, (await service.AddAsync(TenantId, UserId, AgentId,
            new AddAgentMemberRequest(Guid.NewGuid(), AgentMemberRole.Use), default)).Error);
        Assert.Equal(AgentAccessErrors.AccessDenied,
            (await service.RemoveAsync(TenantId, UserId, AgentId, otherId, default)).Error);

        Assert.True((await service.RemoveAsync(TenantId, UserId, AgentId, UserId, default)).IsSuccess);
        Assert.False(repository.Members.ContainsKey(UserId));
        Assert.True(repository.Members.ContainsKey(otherId));
    }

    [Fact]
    public async Task A_department_invitation_gives_its_members_the_role_and_a_personal_invitation_can_raise_it()
    {
        using var fixture = new AgentGroupTests.Fixture();
        await using var db = fixture.NewDb();
        db.ChangeTracker.QueryTrackingBehavior = Microsoft.EntityFrameworkCore.QueryTrackingBehavior.NoTracking;
        var creator = Guid.NewGuid();
        var agent = Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsTracking(db.Set<AgentEntity>()).Single(item => item.Id == fixture.Dev.Id);
        agent.CreatedByUserId = creator;
        var sales = new Lumora.Core.Domain.Entities.DepartmentEntity { TenantId = fixture.TenantId, Name = "Sales" };
        var support = new Lumora.Core.Domain.Entities.DepartmentEntity { TenantId = fixture.TenantId, Name = "Support" };
        Guid seller = Guid.NewGuid(), lead = Guid.NewGuid(), outsider = Guid.NewGuid();
        db.AddRange(sales, support,
            new DepartmentMemberEntity { TenantId = fixture.TenantId, DepartmentId = sales.Id, UserId = seller },
            new DepartmentMemberEntity { TenantId = fixture.TenantId, DepartmentId = sales.Id, UserId = lead },
            new DepartmentMemberEntity { TenantId = fixture.TenantId, DepartmentId = support.Id, UserId = outsider });
        await db.SaveChangesAsync();
        var repository = new AgentMemberRepository(db);
        var service = new AgentMemberService(repository, new AgentAccessService(repository, CurrentUser(ChatOnly)),
            Proxy<ITenantUserRepository>(_ => Task.FromResult(true)), new AddAgentMemberRequestValidator(),
            new UpdateAgentMemberRoleRequestValidator(), Proxy<IAuditLogWriter>(_ => Task.CompletedTask), NullLogger<AgentMemberService>.Instance);

        var added = await service.AddDepartmentAsync(fixture.TenantId, creator, agent.Id, new(sales.Id, AgentMemberRole.Use), default);
        Assert.True(added.IsSuccess, added.Error?.Message);
        Assert.Equal(("Sales", 2), (added.Value!.Name, added.Value.MemberCount));
        Assert.Equal(AgentAccessErrors.DepartmentAlreadyInvited.Code,
            (await service.AddDepartmentAsync(fixture.TenantId, creator, agent.Id, new(sales.Id, AgentMemberRole.Manage), default)).Error!.Code);
        Assert.Equal(AgentAccessErrors.DepartmentNotFound.Code,
            (await service.AddDepartmentAsync(fixture.TenantId, creator, agent.Id, new(Guid.NewGuid(), AgentMemberRole.Use), default)).Error!.Code);
        // Someone without a role cannot invite a department.
        Assert.False((await service.AddDepartmentAsync(fixture.TenantId, seller, agent.Id, new(support.Id, AgentMemberRole.Use), default)).IsSuccess);

        Assert.Equal(AgentMemberRole.Use, AgentPermissions.ToRole(await repository.GetPermissionsAsync(fixture.TenantId, agent.Id, seller, default)));
        Assert.Null(AgentPermissions.ToRole(await repository.GetPermissionsAsync(fixture.TenantId, agent.Id, outsider, default)));
        // A personal invitation above the department's role wins; the department never lowers it.
        Assert.True((await service.AddAsync(fixture.TenantId, creator, agent.Id, new(lead, AgentMemberRole.Manage), default)).IsSuccess);
        Assert.Equal(AgentMemberRole.Manage, AgentPermissions.ToRole(await repository.GetPermissionsAsync(fixture.TenantId, agent.Id, lead, default)));
        Assert.Equal(AgentMemberRole.Manage, AgentPermissions.ToRole((await repository.GetPermissionsForUserAsync(fixture.TenantId, lead, default))[agent.Id]));
        Assert.Equal(AgentMemberRole.Use, AgentPermissions.ToRole((await repository.GetPermissionsForUserAsync(fixture.TenantId, seller, default))[agent.Id]));

        // Joining or leaving the department changes access without touching the agent.
        db.Add(new DepartmentMemberEntity { TenantId = fixture.TenantId, DepartmentId = sales.Id, UserId = outsider });
        await db.SaveChangesAsync();
        Assert.Equal(AgentMemberRole.Use, AgentPermissions.ToRole(await repository.GetPermissionsAsync(fixture.TenantId, agent.Id, outsider, default)));

        var changed = await service.UpdateDepartmentRoleAsync(fixture.TenantId, creator, agent.Id, sales.Id, new(AgentMemberRole.Manage), default);
        Assert.Equal(AgentMemberRole.Manage, changed.Value!.Role);
        Assert.Equal(AgentMemberRole.Manage, AgentPermissions.ToRole(await repository.GetPermissionsAsync(fixture.TenantId, agent.Id, seller, default)));
        var listed = Assert.Single((await service.ListDepartmentsAsync(fixture.TenantId, creator, agent.Id, default)).Value!);
        Assert.Equal((sales.Id, 3, AgentMemberRole.Manage), (listed.DepartmentId, listed.MemberCount, listed.Role));
        Assert.Equal(["Support"], (await service.ListDepartmentCandidatesAsync(fixture.TenantId, creator, agent.Id, null, default)).Value!
            .Select(item => item.Name));

        Assert.True((await service.RemoveDepartmentAsync(fixture.TenantId, creator, agent.Id, sales.Id, default)).IsSuccess);
        Assert.Null(AgentPermissions.ToRole(await repository.GetPermissionsAsync(fixture.TenantId, agent.Id, seller, default)));
        Assert.Equal(AgentMemberRole.Manage, AgentPermissions.ToRole(await repository.GetPermissionsAsync(fixture.TenantId, agent.Id, lead, default)));
    }

    private static AgentMemberService MemberService(FakeMembers repository, bool tenantMember)
    {
        return new AgentMemberService(
            repository,
            new AgentAccessService(repository, CurrentUser(ChatOnly)),
            Proxy<ITenantUserRepository>(method => method.Name == nameof(ITenantUserRepository.IsActiveMemberAsync)
                ? Task.FromResult(tenantMember)
                : throw new NotSupportedException(method.Name)),
            new AddAgentMemberRequestValidator(),
            new UpdateAgentMemberRoleRequestValidator(),
            Proxy<IAuditLogWriter>(_ => Task.CompletedTask),
            NullLogger<AgentMemberService>.Instance);
    }

    private static ICurrentUser CurrentUser(IReadOnlyCollection<string> permissions) =>
        Proxy<ICurrentUser>(method => method.Name == "get_Permissions"
            ? permissions
            : throw new NotSupportedException(method.Name));

    private static T Proxy<T>(Func<MethodInfo, object?> invoke) where T : class
    {
        var proxy = DispatchProxy.Create<T, TestProxy>();
        ((TestProxy)(object)proxy).InvokeMethod = invoke;
        return proxy;
    }

    public class TestProxy : DispatchProxy
    {
        public Func<MethodInfo, object?> InvokeMethod { get; set; } = _ => null;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => InvokeMethod(method!);
    }

    private sealed class FakeMembers(AgentVisibility visibility) : IAgentMemberRepository
    {
        public Dictionary<Guid, AgentMemberEntity> Members { get; } = [];

        public Task<AgentAccessSubject?> GetAccessSubjectAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken) =>
            Task.FromResult(agentId == AgentId ? new AgentAccessSubject(AgentId, visibility, CreatorId) : null);

        public Task<AgentPermission> GetPermissionsAsync(Guid tenantId, Guid agentId, Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(agentId == AgentId && Members.TryGetValue(userId, out var member) ? member.Permissions : AgentPermission.None);

        public Task<AgentMemberEntity?> GetAsync(Guid tenantId, Guid agentId, Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Members.GetValueOrDefault(userId));

        public Task<IReadOnlyList<AgentMemberReadModel>> ListAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AgentMemberReadModel>>(Members.Values
                .Select(member => new AgentMemberReadModel(
                    member.UserId, $"{member.UserId}@example.test", null, member.Permissions, member.InvitedByUserId, member.CreatedAt))
                .ToArray());

        public Task<IReadOnlyList<AgentMemberCandidateReadModel>> ListCandidatesAsync(Guid tenantId, Guid agentId,
            Guid? creatorUserId, string? searchTerm, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AgentMemberCandidateReadModel>>([]);

        public Task<IReadOnlyDictionary<Guid, AgentPermission>> GetPermissionsForUserAsync(
            Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, AgentPermission>>(Members.TryGetValue(userId, out var member)
                ? new Dictionary<Guid, AgentPermission> { [AgentId] = member.Permissions }
                : new Dictionary<Guid, AgentPermission>());

        public Task<AgentMemberCandidateReadModel?> GetUserAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<AgentMemberCandidateReadModel?>(new(userId, $"{userId}@example.test", null));

        public Task<IReadOnlyList<AgentDepartmentGrantReadModel>> ListDepartmentGrantsAsync(Guid tenantId, Guid agentId,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AgentDepartmentGrantReadModel>>([]);

        public Task<IReadOnlyList<AgentDepartmentCandidateReadModel>> ListDepartmentCandidatesAsync(Guid tenantId, Guid agentId,
            string? searchTerm, int limit, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<AgentDepartmentCandidateReadModel>>([]);

        public Task<AgentDepartmentCandidateReadModel?> GetDepartmentAsync(Guid tenantId, Guid departmentId, CancellationToken cancellationToken) =>
            Task.FromResult<AgentDepartmentCandidateReadModel?>(null);

        public Task<AgentDepartmentGrantEntity?> GetDepartmentGrantAsync(Guid tenantId, Guid agentId, Guid departmentId,
            CancellationToken cancellationToken) => Task.FromResult<AgentDepartmentGrantEntity?>(null);

        public void AddDepartmentGrant(AgentDepartmentGrantEntity grant) { }

        public void RemoveDepartmentGrant(AgentDepartmentGrantEntity grant) { }

        public void Add(AgentMemberEntity member) => Members[member.UserId] = member;

        public void Remove(AgentMemberEntity member) => Members.Remove(member.UserId);

        public Task<bool> SaveChangesAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }
}
