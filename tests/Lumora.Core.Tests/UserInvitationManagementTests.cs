using System.Reflection;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Auth.Errors;
using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Application.Features.Auth.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class UserInvitationManagementTests
{
    private static readonly DateTime Now = new(2026, 11, 18, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Lists_only_this_tenant_newest_first_with_derived_status_and_filters()
    {
        using var fixture = new Fixture();
        var pending = await fixture.AddAsync("pending@example.com", requestedHoursAgo: 1);
        var expired = await fixture.AddAsync("expired@example.com", requestedHoursAgo: 50);
        var accepted = await fixture.AddAsync("accepted@example.com", requestedHoursAgo: 5, accepted: true);
        await fixture.AddAsync("other@example.com", requestedHoursAgo: 1, tenantId: Guid.NewGuid());

        var all = await fixture.Service.ListAsync(fixture.TenantId, fixture.ActorId, new UserInvitationListQuery(), default);
        Assert.Equal([pending.Id, accepted.Id, expired.Id], all.Value!.Data.Select(item => item.Id));
        Assert.Equal([UserInvitationStatus.Pending, UserInvitationStatus.Accepted, UserInvitationStatus.Expired],
            all.Value.Data.Select(item => item.Status));
        Assert.Equal(3, all.Value.TotalItems);

        var expiredOnly = await fixture.Service.ListAsync(fixture.TenantId, fixture.ActorId,
            new UserInvitationListQuery { Status = UserInvitationStatus.Expired }, default);
        Assert.Equal(expired.Id, Assert.Single(expiredOnly.Value!.Data).Id);

        var searched = await fixture.Service.ListAsync(fixture.TenantId, fixture.ActorId,
            new UserInvitationListQuery { SearchTerm = "ACCEPT" }, default);
        Assert.Equal(accepted.Id, Assert.Single(searched.Value!.Data).Id);
    }

    [Fact]
    public async Task Someone_who_joined_without_the_link_shows_as_joined_and_cannot_be_reinvited()
    {
        using var fixture = new Fixture();
        // Invited two days ago, then signed up on their own (mixed-case email) instead of using the link.
        var invitation = await fixture.AddAsync("joined@example.com", requestedHoursAgo: 50);
        var joinedAt = Now.AddHours(-30);
        await fixture.AddMemberAsync("Joined@Example.com", joinedAt);
        // A member of another tenant does not count.
        var elsewhere = await fixture.AddAsync("elsewhere@example.com", requestedHoursAgo: 1);
        await fixture.AddMemberAsync("elsewhere@example.com", joinedAt, tenantId: Guid.NewGuid());

        var all = await fixture.Service.ListAsync(fixture.TenantId, fixture.ActorId, new UserInvitationListQuery(), default);
        var joined = all.Value!.Data.Single(item => item.Id == invitation.Id);
        Assert.Equal(UserInvitationStatus.Joined, joined.Status);
        Assert.Equal(new DateTimeOffset(joinedAt), joined.JoinedAt);
        Assert.Equal(UserInvitationStatus.Pending, all.Value.Data.Single(item => item.Id == elsewhere.Id).Status);

        var onlyJoined = await fixture.Service.ListAsync(fixture.TenantId, fixture.ActorId,
            new UserInvitationListQuery { Status = UserInvitationStatus.Joined }, default);
        Assert.Equal(invitation.Id, Assert.Single(onlyJoined.Value!.Data).Id);
        var onlyExpired = await fixture.Service.ListAsync(fixture.TenantId, fixture.ActorId,
            new UserInvitationListQuery { Status = UserInvitationStatus.Expired }, default);
        Assert.Empty(onlyExpired.Value!.Data);

        Assert.Equal(UserInvitationErrors.AlreadyMember,
            (await fixture.Service.ResendAsync(fixture.TenantId, fixture.ActorId, invitation.Id, default)).Error);
        Assert.Null(fixture.Reinvited);
        Assert.True((await fixture.Service.RevokeAsync(fixture.TenantId, fixture.ActorId, invitation.Id, default)).IsSuccess);
    }

    [Fact]
    public async Task Non_members_cannot_manage_invitations()
    {
        using var fixture = new Fixture(member: false);
        var invitation = await fixture.AddAsync("pending@example.com", requestedHoursAgo: 1);

        Assert.Equal(UserInvitationErrors.Forbidden,
            (await fixture.Service.ListAsync(fixture.TenantId, fixture.ActorId, new UserInvitationListQuery(), default)).Error);
        Assert.Equal(UserInvitationErrors.Forbidden,
            (await fixture.Service.RevokeAsync(fixture.TenantId, fixture.ActorId, invitation.Id, default)).Error);
    }

    [Fact]
    public async Task Revoke_deletes_an_open_invitation_and_audits_it_but_keeps_accepted_ones()
    {
        using var fixture = new Fixture();
        var pending = await fixture.AddAsync("pending@example.com", requestedHoursAgo: 1);
        var accepted = await fixture.AddAsync("accepted@example.com", requestedHoursAgo: 5, accepted: true);

        Assert.True((await fixture.Service.RevokeAsync(fixture.TenantId, fixture.ActorId, pending.Id, default)).IsSuccess);
        Assert.False(await fixture.Db.UserInvitation.AnyAsync(item => item.Id == pending.Id));
        Assert.Equal("UserInvitationRevoked", Assert.Single(fixture.Audits));

        Assert.Equal(UserInvitationErrors.AlreadyAccepted,
            (await fixture.Service.RevokeAsync(fixture.TenantId, fixture.ActorId, accepted.Id, default)).Error);
        Assert.Equal(UserInvitationErrors.NotFound,
            (await fixture.Service.RevokeAsync(fixture.TenantId, fixture.ActorId, Guid.NewGuid(), default)).Error);
    }

    [Fact]
    public async Task Resend_reinvites_the_same_email_and_portal()
    {
        using var fixture = new Fixture();
        var expired = await fixture.AddAsync("expired@example.com", requestedHoursAgo: 50);

        var result = await fixture.Service.ResendAsync(fixture.TenantId, fixture.ActorId, expired.Id, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(new InviteUserRequest("expired@example.com", "http://localhost:3000"), fixture.Reinvited);
        Assert.Equal("UserInvitationResent", Assert.Single(fixture.Audits));
    }

    private sealed class Fixture : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create();
        public Guid TenantId { get; } = Guid.NewGuid();
        public Guid ActorId { get; } = Guid.NewGuid();
        public List<string> Audits { get; } = [];
        public InviteUserRequest? Reinvited { get; private set; }
        public UserInvitationManagementService Service { get; }

        public Fixture(bool member = true)
        {
            var memberships = Stub<ITenantUserRepository>((method, args) =>
            {
                Assert.Equal(nameof(ITenantUserRepository.IsActiveMemberAsync), method.Name);
                return Task.FromResult(member && (Guid)args![0]! == TenantId && (Guid)args[1]! == ActorId);
            });
            var invites = Stub<IUserInvitationService>((method, args) =>
            {
                Assert.Equal(nameof(IUserInvitationService.InviteAsync), method.Name);
                Reinvited = (InviteUserRequest)args![2]!;
                return Task.FromResult(Result<UserInvitationResponse>.Success(new(Reinvited.Email, Now.AddHours(48))));
            });
            var auditor = Stub<IAdminActionAuditor>((method, args) =>
            {
                if (method.Name == "get_CanAudit") return true;
                Audits.Add((string)args![0]!);
                return Task.CompletedTask;
            });
            Service = new UserInvitationManagementService(new UserInvitationRepository(Db), memberships, invites, auditor,
                new UnitOfWork(Db), new FixedTime(Now));
        }

        public async Task<UserInvitationEntity> AddAsync(string email, int requestedHoursAgo, bool accepted = false, Guid? tenantId = null)
        {
            var requestedAt = Now.AddHours(-requestedHoursAgo);
            var invitation = new UserInvitationEntity
            {
                TenantId = tenantId ?? TenantId,
                Email = email,
                TokenHash = Guid.NewGuid().ToString("N"),
                PortalOrigin = "http://localhost:3000",
                RequestedAt = requestedAt,
                QueuedAt = requestedAt,
                ExpiresAt = requestedAt.AddHours(48),
                AcceptedAt = accepted ? requestedAt.AddHours(1) : null
            };
            Db.UserInvitation.Add(invitation);
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
            return invitation;
        }

        public async Task AddMemberAsync(string email, DateTime joinedAt, Guid? tenantId = null)
        {
            var user = new UserEntity { Email = email, IsActive = true, IsVerified = true };
            Db.User.Add(user);
            Db.TenantUser.Add(new TenantUserEntity
            {
                TenantId = tenantId ?? TenantId,
                UserId = user.Id,
                Status = TenantUserStatus.Active,
                JoinedAt = joinedAt
            });
            await Db.SaveChangesAsync();
            Db.ChangeTracker.Clear();
        }

        public void Dispose() => Db.Dispose();
    }

    private sealed class FixedTime(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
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
