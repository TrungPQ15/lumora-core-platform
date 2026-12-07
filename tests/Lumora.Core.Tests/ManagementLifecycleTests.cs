using Lumora.Core.Infrastructure.Persistence;
using System.Reflection;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Agents.Validators;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class ManagementLifecycleTests
{
    // Roles per tenant (2026-11-26): the Users page suspends and resumes the membership in the current tenant only.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Membership_status_changes_in_the_tenant_only_and_leaves_the_account(bool active)
    {
        var tenantId = Guid.NewGuid();
        var user = new UserEntity { IsActive = true, IsVerified = true };
        var membership = new TenantUserEntity
        {
            TenantId = tenantId,
            UserId = user.Id,
            User = user,
            Status = active ? TenantUserStatus.Suspended : TenantUserStatus.Active
        };
        var calls = new List<string>();
        var service = new UserManagementService(
            Stub<IUserRepository>((method, _) => throw new InvalidOperationException(method.Name)),
            Saving(calls), Recoverable(), Members(membership));

        var result = await service.SetActiveAsync(tenantId, user.Id, Guid.NewGuid(), active, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(active ? TenantUserStatus.Active : TenantUserStatus.Suspended, membership.Status);
        Assert.True(user.IsActive);
        Assert.Equal(["begin", "save", "commit", "dispose"], calls);
    }

    [Fact]
    public async Task Nobody_changes_or_removes_themselves_and_invited_or_unverified_people_have_no_status_change()
    {
        var actor = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var user = new UserEntity { IsVerified = false };
        var membership = new TenantUserEntity { TenantId = tenantId, UserId = user.Id, User = user, Status = TenantUserStatus.Invited };
        var service = new UserManagementService(
            Stub<IUserRepository>((_, _) => Task.FromResult<UserEntity?>(user)),
            Saving([]), Recoverable(), Members(membership));
        Assert.Equal(UserErrors.SelfLifecycleChange,
            (await service.SetActiveAsync(tenantId, actor, actor, false, default)).Error);
        Assert.Equal(UserErrors.SelfLifecycleChange, (await service.RemoveFromTenantAsync(tenantId, actor, actor, default)).Error);
        Assert.Equal(UserErrors.SelfLifecycleChange, (await service.DeleteAsync(actor, actor, default)).Error);
        Assert.Equal(UserErrors.VerificationRequired,
            (await service.SetActiveAsync(tenantId, user.Id, actor, true, default)).Error);
        Assert.Equal(UserErrors.NotFound,
            (await service.SetActiveAsync(Guid.NewGuid(), user.Id, actor, true, default)).Error);
    }

    internal static ITenantUserRepository Members(params TenantUserEntity[] memberships) =>
        Stub<ITenantUserRepository>((method, args) => method.Name == nameof(ITenantUserRepository.GetByTenantAndUserAsync)
            ? Task.FromResult(memberships.FirstOrDefault(row => row.TenantId == (Guid)args![0]! && row.UserId == (Guid)args[1]!))
            : throw new InvalidOperationException(method.Name));

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public async Task Account_delete_requires_inactive_and_repository_confirmation(
        bool active, bool unused, bool succeeds)
    {
        var user = new UserEntity { IsActive = active, IsVerified = true };
        var deleteCalls = 0;
        var service = new UserManagementService(Stub<IUserRepository>((method, _) => method.Name switch
        {
            nameof(IUserRepository.GetByIdAsync) => Task.FromResult<UserEntity?>(user),
            nameof(IUserRepository.TryDeleteUnusedAsync) => Delete(),
            _ => throw new InvalidOperationException(method.Name)
        }), Saving([]), Recoverable(), Members());
        var result = await service.DeleteAsync(user.Id, Guid.NewGuid(), default);
        Assert.Equal(succeeds, result.IsSuccess);
        Assert.Equal(active ? 0 : 1, deleteCalls);
        if (!succeeds) Assert.Equal(active ? UserErrors.DeactivateBeforeDelete : UserErrors.HasRelatedData, result.Error);
        Task<bool> Delete() { deleteCalls++; return Task.FromResult(unused); }
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task Model_delete_preserves_assigned_models_and_history(bool enabled, bool inUse, bool succeeds)
    {
        var deployment = new AiModelDeploymentEntity { IsEnabled = enabled };
        var calls = 0;
        var models = Stub<IAiModelDeploymentRepository>((method, _) => method.Name switch
        {
            nameof(IAiModelDeploymentRepository.GetByIdAsync) => Task.FromResult<AiModelDeploymentEntity?>(deployment),
            nameof(IAiModelDeploymentRepository.IsInUseAsync) => Task.FromResult(inUse),
            nameof(IAiModelDeploymentRepository.TryDeleteUnusedAsync) => Delete(),
            _ => throw new InvalidOperationException(method.Name)
        });
        var service = new AiModelDeploymentCommandService(models, Saving([]),
            new CreateAiModelDeploymentCommandValidator(), new UpdateAiModelDeploymentCommandValidator(),
            new EnableAiModelDeploymentCommandValidator(), new DisableAiModelDeploymentCommandValidator());
        var result = await service.DeleteAsync(deployment.Id, default);
        Assert.Equal(succeeds, result.IsSuccess);
        Assert.Equal(succeeds ? 1 : 0, calls);
        if (!succeeds) Assert.Equal(enabled ? AiModelDeploymentErrors.DisableBeforeDelete : AiModelDeploymentErrors.InUse, result.Error);
        Task<bool> Delete() { calls++; return Task.FromResult(true); }
    }

    [Fact]
    public async Task Marking_a_deployment_default_unmarks_the_other_default_of_its_type()
    {
        var previous = new AiModelDeploymentEntity { Type = AiModelType.Chat, IsDefault = true };
        var other = new AiModelDeploymentEntity { Type = AiModelType.Chat };
        var updated = new List<AiModelDeploymentEntity>();
        var repository = Stub<IAiModelDeploymentRepository>((method, args) => method.Name switch
        {
            nameof(IAiModelDeploymentRepository.ExistsByDeploymentNameAsync) => Task.FromResult(false),
            nameof(IAiModelDeploymentRepository.AddAsync) => Task.CompletedTask,
            nameof(IAiModelDeploymentRepository.ListByTypeAsync) =>
                Task.FromResult<IReadOnlyList<AiModelDeploymentEntity>>([previous, other]),
            nameof(IAiModelDeploymentRepository.Update) => Record((AiModelDeploymentEntity)args![0]!),
            _ => throw new InvalidOperationException(method.Name)
        });
        var service = new AiModelDeploymentCommandService(repository, Saving([]),
            new CreateAiModelDeploymentCommandValidator(), new UpdateAiModelDeploymentCommandValidator(),
            new EnableAiModelDeploymentCommandValidator(), new DisableAiModelDeploymentCommandValidator());

        var result = await service.CreateAsync(new("GPT-5.5", AiModelType.Chat, "gpt-5.5", "gpt-5.5", IsDefault: true,
            InputUsdPerMillionTokens: 2.5m, OutputUsdPerMillionTokens: 15m), default);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value!.IsDefault);
        Assert.False(previous.IsDefault);
        Assert.Equal([previous], updated);
        object? Record(AiModelDeploymentEntity entity) { updated.Add(entity); return null; }
    }

    [Fact]
    public async Task Model_delete_reports_a_concurrent_reference_instead_of_success()
    {
        var model = new AiModelDeploymentEntity { IsEnabled = false };
        var repository = Stub<IAiModelDeploymentRepository>((method, _) => method.Name switch
        {
            nameof(IAiModelDeploymentRepository.GetByIdAsync) => Task.FromResult<AiModelDeploymentEntity?>(model),
            nameof(IAiModelDeploymentRepository.IsInUseAsync) => Task.FromResult(false),
            nameof(IAiModelDeploymentRepository.TryDeleteUnusedAsync) => Task.FromResult(false),
            _ => throw new InvalidOperationException(method.Name)
        });
        var service = new AiModelDeploymentCommandService(repository, Saving([]),
            new CreateAiModelDeploymentCommandValidator(), new UpdateAiModelDeploymentCommandValidator(),
            new EnableAiModelDeploymentCommandValidator(), new DisableAiModelDeploymentCommandValidator());
        Assert.Equal(AiModelDeploymentErrors.InUse, (await service.DeleteAsync(model.Id, default)).Error);
    }

    [Theory]
    [InlineData(AgentStatus.Archived, true)]
    [InlineData(AgentStatus.Ready, false)]
    [InlineData(AgentStatus.Published, false)]
    [InlineData(AgentStatus.Archived, false, true)]
    public async Task Restore_requires_archived_and_never_implicitly_publishes(
        AgentStatus status, bool succeeds, bool deletionStarted = false)
    {
        var agent = new AgentEntity
        {
            TenantId = Guid.NewGuid(),
            Status = status,
            ArchivedAt = DateTime.UtcNow,
            DeletionStartedAt = deletionStarted ? DateTime.UtcNow : null
        };
        var calls = new List<string>();
        var agents = Stub<IAgentRepository>((method, args) =>
        {
            if (method.Name == nameof(IAgentRepository.GetByIdForTenantAsync))
            {
                Assert.Equal(agent.Id, args![0]);
                Assert.Equal(agent.TenantId, args[1]);
                return Task.FromResult<AgentEntity?>(agent);
            }
            if (method.Name == nameof(IAgentRepository.Update)) return null;
            throw new InvalidOperationException(method.Name);
        });
        var service = new AgentCommandService(agents,
            Stub<IAiModelDeploymentRepository>((_, _) => throw new InvalidOperationException()),
            Saving(calls), new CreateAgentCommandValidator(), new UpdateAgentCommandValidator(),
            new ArchiveAgentCommandValidator(), new PublishAgentCommandValidator(),
            Stub<IAgentOntologyScopeService>((_, _) => Task.FromResult<AppError?>(null)));
        Assert.Equal(succeeds, (await service.RestoreAsync(agent.Id, agent.TenantId, default)).IsSuccess);
        Assert.Equal(succeeds ? 1 : 0, calls.Count);
        if (succeeds)
        {
            Assert.Equal(AgentStatus.Ready, agent.Status);
            Assert.False(agent.IsPublished);
            Assert.Null(agent.ArchivedAt);
        }
    }

    [Theory]
    [InlineData(DefaultRoles.SuperAdminId)]
    [InlineData(DefaultRoles.MemberId)]
    [InlineData(DefaultRoles.OwnerId)]
    [InlineData(DefaultRoles.AdminId)]
    public async Task Built_in_roles_cannot_be_deleted_even_if_no_users_are_assigned(int roleId)
    {
        var service = new RoleService(
            Stub<IRoleRepository>((_, _) => throw new InvalidOperationException("Must not delete a built-in role.")),
            Stub<IRolePermissionRepository>((_, _) => throw new InvalidOperationException()),
            Stub<IPermissionRepository>((_, _) => throw new InvalidOperationException()), Saving([]), Recoverable(),
            new TestCurrentUser { Permissions = [Permissions.Role.ManagePlatformRoles] });
        Assert.Equal(RoleErrors.BuiltIn, (await service.DeleteAsync(roleId, default)).Error);
    }

    internal static IUnitOfWork Saving(List<string> calls) => Stub<IUnitOfWork>((method, _) =>
    {
        if (method.Name == nameof(IUnitOfWork.BeginAuthorizationChangeAsync))
        {
            calls.Add("begin");
            return Task.FromResult<IUnitOfWorkTransaction>(new AuthorizationTransaction(calls));
        }
        Assert.Equal(nameof(IUnitOfWork.SaveChangesAsync), method.Name);
        calls.Add("save");
        return Task.FromResult(1);
    });

    internal static IUserRoleRepository Recoverable(bool remaining = true) =>
        Stub<IUserRoleRepository>((method, _) => method.Name == nameof(IUserRoleRepository.HasActiveAdministratorAsync)
            ? Task.FromResult(remaining) : throw new InvalidOperationException(method.Name));

    internal sealed class AuthorizationTransaction(List<string> calls) : IUnitOfWorkTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken = default)
        {
            calls.Add("commit");
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync()
        {
            calls.Add("dispose");
            return ValueTask.CompletedTask;
        }
    }

    internal static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Handler>();
        ((Handler)(object)proxy).InvokeHandler = handler;
        return proxy;
    }

    public class Handler : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> InvokeHandler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => InvokeHandler(method!, args);
    }
}
