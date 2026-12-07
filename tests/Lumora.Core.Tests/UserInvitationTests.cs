using Lumora.Core.Infrastructure.Persistence;
using System.Reflection;
using System.Text.Json;
using Lumora.Identity.Platform.Abstractions.Interfaces;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Auth.Errors;
using Lumora.Core.Application.Features.Auth.Messages;
using Lumora.Core.Application.Features.Auth.Services;
using Lumora.Core.Application.Features.Auth.Validators;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Repositories;
using Lumora.Core.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class UserInvitationTests
{
    [Fact]
    public async Task Invite_saves_encrypted_outbox_without_creating_an_account_or_sending_email()
    {
        await using var fixture = await Fixture.CreateAsync();
        var result = await fixture.InviteAsync();
        Assert.True(result.IsSuccess);
        var invitation = await fixture.Context.UserInvitation.SingleAsync();
        Assert.Equal("invited@example.test", invitation.Email);
        Assert.Equal(fixture.Clock.Now.AddHours(48), new DateTimeOffset(invitation.ExpiresAt));
        Assert.Equal(64, invitation.TokenHash.Length);
        Assert.NotEqual(fixture.Token, invitation.TokenHash);
        Assert.NotEqual(fixture.Token, invitation.ProtectedToken);
        Assert.Null(invitation.QueuedAt);
        Assert.Equal(1, await fixture.Context.User.CountAsync());
        Assert.Equal(1, fixture.Commits);
    }

    [Fact]
    public async Task New_recipient_sets_password_and_gains_only_Member_and_invited_tenant_once()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.InviteAsync();
        var token = fixture.Token;
        var details = await fixture.Service.InspectAsync(token, default);
        Assert.False(details.Value!.RequiresSignIn);
        var accepted = await fixture.Service.AcceptAsync(new(token, " New ", " Member ", "NoTrimming! "), null, default);
        Assert.True(accepted.IsSuccess);
        var user = await fixture.Context.User.SingleAsync(user => user.Email == fixture.Email);
        Assert.True(user.IsActive && user.IsVerified);
        Assert.Equal("hash:NoTrimming! ", user.PasswordHash);
        Assert.Equal("New", user.FirstName);
        // Roles per tenant (2026-11-26): Member in the invited tenant, nothing on the account.
        Assert.Empty(await fixture.Context.UserRole.ToListAsync());
        var member = await fixture.Context.TenantUser.SingleAsync(member => member.UserId == user.Id);
        Assert.Equal(DefaultRoles.MemberId, (await fixture.Context.TenantUserRole.SingleAsync(row => row.TenantUserId == member.Id)).RoleId);
        Assert.Equal(fixture.Tenant.Id, member.TenantId);
        Assert.Equal(TenantUserStatus.Active, member.Status);
        Assert.True(member.IsDefault);
        Assert.Null((await fixture.Context.UserInvitation.SingleAsync()).ProtectedToken);
        Assert.False((await fixture.Service.AcceptAsync(new(token, null, null, "AnotherPassword!"), null, default)).IsSuccess);
        Assert.False((await fixture.Service.InspectAsync(token, default)).IsSuccess);
        Assert.Equal("hash:NoTrimming! ", user.PasswordHash);
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("inactive-tenant")]
    [InlineData("invalid")]
    public async Task Invalid_invitations_cannot_create_accounts(string scenario)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.InviteAsync();
        var token = fixture.Token;
        if (scenario == "expired") fixture.Clock.Now = fixture.Clock.Now.AddHours(48);
        if (scenario == "inactive-tenant") fixture.Tenant.IsActive = false;
        await fixture.Context.SaveChangesAsync();
        if (scenario == "invalid") token = new string('A', 64);
        Assert.False((await fixture.Service.AcceptAsync(new(token, null, null, "Synthetic123!"), null, default)).IsSuccess);
        Assert.Equal(1, await fixture.Context.User.CountAsync());
    }

    [Fact]
    public async Task Resend_is_throttled_and_rotates_the_one_use_link()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.InviteAsync();
        var old = fixture.Token;
        Assert.Equal(UserInvitationErrors.Cooldown, (await fixture.InviteAsync()).Error);
        fixture.Clock.Now = fixture.Clock.Now.AddSeconds(60);
        Assert.True((await fixture.InviteAsync()).IsSuccess);
        Assert.NotEqual(old, fixture.Token);
        Assert.False((await fixture.Service.InspectAsync(old, default)).IsSuccess);
        Assert.True((await fixture.Service.InspectAsync(fixture.Token, default)).IsSuccess);
        Assert.Equal(1, await fixture.Context.UserInvitation.CountAsync());
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("wrong", false)]
    [InlineData("correct", true)]
    public async Task Existing_account_requires_matching_authenticated_recipient_and_keeps_credentials(string? actor, bool success)
    {
        await using var fixture = await Fixture.CreateAsync();
        var user = await fixture.AddExistingAsync();
        await fixture.InviteAsync();
        Assert.True((await fixture.Service.InspectAsync(fixture.Token, default)).Value!.RequiresSignIn);
        var actorId = actor == "correct" ? user.Id : actor == "wrong" ? fixture.Actor.Id : (Guid?)null;
        var result = await fixture.Service.AcceptAsync(new(fixture.Token, "Changed", null, null), actorId, default);
        Assert.Equal(success, result.IsSuccess);
        Assert.Equal("existing-hash", user.PasswordHash);
        Assert.True(user.TwoFactorEnabled);
        Assert.Equal("protected-existing-secret", user.TwoFactorSecretProtected);
        Assert.Equal("Existing", user.FirstName);
        var assignments = await fixture.Context.UserRole.ToListAsync();
        Assert.Empty(assignments);
        Assert.Equal(success ? 2 : 1, await fixture.Context.TenantUser.CountAsync());
        Assert.Equal(success ? 1 : 0, await fixture.Context.TenantUserRole.CountAsync());
    }

    [Fact]
    public async Task Acceptance_gives_Member_in_the_tenant_once_and_leaves_platform_roles_alone()
    {
        await using var fixture = await Fixture.CreateAsync();
        var user = await fixture.AddExistingAsync();
        fixture.Context.UserRole.Add(new UserRoleEntity { UserId = user.Id, RoleId = DefaultRoles.SuperAdminId });
        await fixture.Context.SaveChangesAsync();
        await fixture.InviteAsync();
        var token = fixture.Token;

        Assert.True((await fixture.Service.AcceptAsync(new(token, null, null, null), user.Id, default)).IsSuccess);
        Assert.False((await fixture.Service.AcceptAsync(new(token, null, null, null), user.Id, default)).IsSuccess);
        var platform = Assert.Single(await fixture.Context.UserRole.Where(row => row.UserId == user.Id).ToListAsync());
        Assert.Equal(DefaultRoles.SuperAdminId, platform.RoleId);
        var membership = await fixture.Context.TenantUser.SingleAsync(row => row.UserId == user.Id && row.TenantId == fixture.Tenant.Id);
        Assert.Equal(DefaultRoles.MemberId, Assert.Single(await fixture.Context.TenantUserRole
            .Where(row => row.TenantUserId == membership.Id).ToListAsync()).RoleId);
        Assert.Equal("existing-hash", user.PasswordHash);
    }

    [Fact]
    public async Task Existing_password_cannot_be_reset_even_with_matching_session()
    {
        await using var fixture = await Fixture.CreateAsync();
        var user = await fixture.AddExistingAsync();
        await fixture.InviteAsync();
        var result = await fixture.Service.AcceptAsync(new(fixture.Token, null, null, "Replacement123!"), user.Id, default);
        Assert.Equal(UserInvitationErrors.SignInRequired, result.Error);
        Assert.Equal("existing-hash", user.PasswordHash);
        Assert.Null((await fixture.Context.UserInvitation.SingleAsync()).AcceptedAt);
    }

    [Theory]
    [InlineData(TenantUserStatus.Active)]
    [InlineData(TenantUserStatus.Removed)]
    [InlineData(TenantUserStatus.Suspended)]
    public async Task Invite_never_reactivates_existing_or_blocked_membership(TenantUserStatus status)
    {
        await using var fixture = await Fixture.CreateAsync();
        var user = await fixture.AddExistingAsync();
        fixture.Context.TenantUser.Add(new() { UserId = user.Id, TenantId = fixture.Tenant.Id, Status = status });
        await fixture.Context.SaveChangesAsync();
        Assert.False((await fixture.InviteAsync()).IsSuccess);
        Assert.Empty(await fixture.Context.UserInvitation.ToListAsync());
    }

    [Fact]
    public async Task Recipient_suspended_after_invite_cannot_accept_or_bypass_signin()
    {
        await using var fixture = await Fixture.CreateAsync();
        var user = await fixture.AddExistingAsync();
        await fixture.InviteAsync();
        user.IsActive = false;
        await fixture.Context.SaveChangesAsync();
        Assert.False((await fixture.Service.ValidateSignInAsync(fixture.Token, user.Id, default)).IsSuccess);
        Assert.False((await fixture.Service.AcceptAsync(new(fixture.Token, null, null, null), user.Id, default)).IsSuccess);
    }

    [Theory]
    [InlineData("https://attacker.example")]
    [InlineData("http://portal.example.test")]
    [InlineData("https://portal.example.test/path")]
    [InlineData("https://portal.example.test?redirect=other")]
    [InlineData("https://user:password@portal.example.test")]
    public async Task Invite_rejects_unregistered_or_unsafe_portal_origin(string origin)
    {
        await using var fixture = await Fixture.CreateAsync();
        var result = await fixture.Service.InviteAsync(fixture.Tenant.Id, fixture.Actor.Id, new(fixture.Email, origin), default);
        Assert.Equal(UserInvitationErrors.InvalidOrigin, result.Error);
        Assert.Empty(await fixture.Context.UserInvitation.ToListAsync());
    }

    [Fact]
    public async Task Invite_checks_actor_membership_not_just_permission_or_tenant_hint()
    {
        await using var fixture = await Fixture.CreateAsync();
        var result = await fixture.Service.InviteAsync(fixture.Tenant.Id, Guid.NewGuid(), new(fixture.Email, fixture.Origin), default);
        Assert.Equal(UserInvitationErrors.Forbidden, result.Error);
    }

    [Fact]
    public async Task Durable_outbox_retries_queue_failure_and_clears_secret_only_after_success()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.InviteAsync();
        var token = fixture.Token;
        var shouldFail = true;
        var calls = 0;
        var queue = Stub<IQueueMessagePublisher>((method, args) =>
        {
            Assert.Equal(nameof(IQueueMessagePublisher.PublishAsync), method.Name);
            Assert.Equal(ServiceBusQueueNames.UserInvitations, args![0]);
            var message = Assert.IsType<UserInvitationEmailMessage>(args[1]);
            Assert.Equal(token, message.Token);
            calls++;
            return shouldFail ? Task.FromException(new InvalidOperationException("Synthetic queue outage")) : Task.CompletedTask;
        });
        var outbox = Stub<IUserInvitationRepository>((method, args) => method.Name switch
        {
            nameof(IUserInvitationRepository.ListPendingDeliveryAsync) =>
                fixture.Invitations.ListPendingDeliveryAsync((DateTime)args![0]!, (CancellationToken)args[1]!),
            nameof(IUserInvitationRepository.MarkQueuedAsync) => MarkQueuedAsync(),
            nameof(IUserInvitationRepository.ClaimDeliveryAsync) => ClaimAsync((DateTime)args![2]!),
            nameof(IUserInvitationRepository.ReleaseDeliveryAsync) => ReleaseAsync(),
            _ => throw new InvalidOperationException(method.Name)
        });
        // The in-memory provider has no ExecuteUpdate: the same conditions, on the tracked row.
        async Task<bool> ClaimAsync(DateTime now)
        {
            var row = await fixture.Context.UserInvitation.SingleAsync();
            if (row.ProtectedToken is null || row.QueuedAt is { } at && at >= now - UserInvitationDelivery.ClaimTimeout) return false;
            row.QueuedAt = now;
            await fixture.Context.SaveChangesAsync();
            return true;
        }
        async Task ReleaseAsync()
        {
            var row = await fixture.Context.UserInvitation.SingleAsync();
            row.QueuedAt = null;
            await fixture.Context.SaveChangesAsync();
        }
        async Task MarkQueuedAsync()
        {
            var row = await fixture.Context.UserInvitation.SingleAsync();
            row.QueuedAt = fixture.Clock.Now.UtcDateTime;
            row.ProtectedToken = null;
            await fixture.Context.SaveChangesAsync();
        }
        var dispatcher = new UserInvitationDeliveryDispatcher(outbox, fixture.Protector, queue, fixture.Clock);
        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchPendingAsync(default));
        fixture.Context.ChangeTracker.Clear();
        var invitation = await fixture.Context.UserInvitation.SingleAsync();
        Assert.Null(invitation.QueuedAt);
        Assert.NotNull(invitation.ProtectedToken);
        shouldFail = false;
        fixture.Context.ChangeTracker.Clear();
        await dispatcher.DispatchPendingAsync(default);
        fixture.Context.ChangeTracker.Clear();
        invitation = await fixture.Context.UserInvitation.SingleAsync();
        Assert.NotNull(invitation.QueuedAt);
        Assert.Null(invitation.ProtectedToken);
        await dispatcher.DispatchPendingAsync(default);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Validators_reject_short_tokens_and_passwords_but_allow_existing_account_acceptance_without_password()
    {
        Assert.False(new InviteUserRequestValidator().Validate(new InviteUserRequest("invalid", "https://portal.example.test")).IsValid);
        Assert.False(new UserInvitationTokenRequestValidator().Validate(new UserInvitationTokenRequest("short")).IsValid);
        Assert.False(new AcceptUserInvitationRequestValidator().Validate(new AcceptUserInvitationRequest(new string('A', 64), null, null, "short")).IsValid);
        Assert.True(new AcceptUserInvitationRequestValidator().Validate(new AcceptUserInvitationRequest(new string('A', 64), null, null, null)).IsValid);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public readonly TestDb Context = new(new DbContextOptionsBuilder<CoreTestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public readonly TestClock Clock = new();
        public readonly TenantEntity Tenant = new() { Name = "Invitation test", Slug = "invite-test", IsActive = true };
        public readonly UserEntity Actor = new() { Email = "actor@example.test", IsActive = true, IsVerified = true };
        public readonly IIdentitySecretProtector Protector = Stub<IIdentitySecretProtector>((method, args) =>
            method.Name == nameof(IIdentitySecretProtector.Protect)
                ? "protected:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes((string)args![0]!))
                : System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(((string)args![0]!)[10..])));
        public readonly string Email = "invited@example.test";
        public readonly string Origin = "https://portal.example.test";
        public UserInvitationService Service { get; private set; } = null!;
        public IUserInvitationRepository Invitations { get; private set; } = null!;
        public int Commits;
        public string Token => Protector.Unprotect(Context.UserInvitation.Local.Single().ProtectedToken!);

        public static async Task<Fixture> CreateAsync()
        {
            var fixture = new Fixture();
            fixture.Tenant.Domains.Add(new() { TenantId = fixture.Tenant.Id, HostName = "portal.example.test", IsActive = true });
            fixture.Context.AddRange(fixture.Tenant, fixture.Actor,
                new RoleEntity { Id = 2, Name = DefaultRoles.Member },
                new TenantUserEntity { TenantId = fixture.Tenant.Id, UserId = fixture.Actor.Id, Status = TenantUserStatus.Active });
            await fixture.Context.SaveChangesAsync();
            fixture.Invitations = new UserInvitationRepository(fixture.Context);
            var unit = Stub<IUnitOfWork>((method, _) => method.Name switch
            {
                nameof(IUnitOfWork.SaveChangesAsync) => fixture.Context.SaveChangesAsync(),
                nameof(IUnitOfWork.BeginAuthorizationChangeAsync) => Task.FromResult<IUnitOfWorkTransaction>(new TestTransaction(() => fixture.Commits++)),
                _ => throw new InvalidOperationException(method.Name)
            });
            var passwords = Stub<IPasswordService>((method, args) => method.Name == nameof(IPasswordService.HashPassword)
                ? "hash:" + args![1] : throw new InvalidOperationException(method.Name));
            fixture.Service = new(fixture.Invitations, new TenantRepository(fixture.Context),
                new TenantUserRepository(fixture.Context), new UserRepository(fixture.Context, []),
                passwords, fixture.Protector, unit, fixture.Clock);
            return fixture;
        }

        public Task<Lumora.Core.Application.Common.Result<UserInvitationResponse>> InviteAsync() =>
            Service.InviteAsync(Tenant.Id, Actor.Id, new(" INVITED@EXAMPLE.TEST ", Origin), default);

        public async Task<UserEntity> AddExistingAsync()
        {
            var user = new UserEntity
            {
                Email = Email,
                FirstName = "Existing",
                PasswordHash = "existing-hash",
                IsActive = true,
                IsVerified = true,
                TwoFactorEnabled = true,
                TwoFactorSecretProtected = "protected-existing-secret"
            };
            Context.User.Add(user);
            await Context.SaveChangesAsync();
            return user;
        }
        public ValueTask DisposeAsync() => Context.DisposeAsync();
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestDb(DbContextOptions<CoreTestDbContext> options) : CoreTestDbContext(options)
    {
        protected override void ConfigureConventions(ModelConfigurationBuilder builder) =>
            builder.Properties<JsonDocument>().HaveConversion<JsonDocumentConverter>();
    }

    private sealed class JsonDocumentConverter() : ValueConverter<JsonDocument, string>(
        value => value.RootElement.GetRawText(),
        value => JsonDocument.Parse(value, new JsonDocumentOptions()));

    private sealed class TestTransaction(Action commit) : IUnitOfWorkTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken = default) { commit(); return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var stub = DispatchProxy.Create<T, MethodStub>();
        ((MethodStub)(object)stub).Handler = handler;
        return stub;
    }
    public class MethodStub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }
}
