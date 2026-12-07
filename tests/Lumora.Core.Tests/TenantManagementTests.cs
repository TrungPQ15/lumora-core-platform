using Lumora.Core.Infrastructure.Persistence;
using System.Text.Json;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Tenants.Contracts;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Features.Tenants.Queries;
using Lumora.Core.Application.Features.Tenants.Services;
using Lumora.Core.Application.Features.Tenants.Validators;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Constants;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class TenantManagementTests
{
    [Fact]
    public async Task Tenant_status_actions_preserve_domains_and_update_cannot_bypass_them()
    {
        using var fixture = new Fixture();
        var tenant = fixture.CreateTenant(TenantAccessMode.Public, "status.example.com");
        var changed = await fixture.TenantManagement.UpdateAsync(tenant.Id,
            new UpdateTenantRequest(tenant.Name, tenant.Slug, null, null, tenant.AccessMode, false, null), default);
        Assert.Equal(TenantErrors.StatusActionRequired, changed.Error);
        Assert.True(tenant.IsActive);
        Assert.True((await fixture.TenantManagement.DeactivateAsync(tenant.Id, default)).IsSuccess);
        Assert.False(tenant.IsActive);
        Assert.Single(tenant.Domains);
        Assert.True((await fixture.TenantManagement.ActivateAsync(tenant.Id, default)).IsSuccess);
        Assert.True(tenant.IsActive);
        Assert.Single(tenant.Domains);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a valid host")]
    [InlineData("null")]
    public async Task Invalid_or_unknown_origin_hint_cannot_fall_back_to_a_private_membership(string originUrl)
    {
        using var fixture = new Fixture();
        await fixture.Db.Database.EnsureCreatedAsync();
        var user = fixture.CreateUser("origin-test@example.com", isActive: true, isVerified: true);
        var membership = await fixture.Memberships.AddAsync(
            DefaultTenants.ManageId, new AddTenantMemberRequest(user.Email), default);
        Assert.True(membership.IsSuccess);

        var signup = await fixture.Authentication.GetPublicTenantIdForSignupAsync(originUrl, default);
        Assert.False(signup.IsSuccess);
        var login = await fixture.Authentication.GetTenantIdForAuthenticatedUserAsync(
            originUrl, user.Id, allowDevelopmentLoopbackFallback: false, default);
        Assert.False(login.IsSuccess);
    }

    [Theory]
    [InlineData("localhost:3000")]
    [InlineData("http://localhost:3000")]
    public async Task Seeded_manage_tenant_resolves_localhost_with_public_access_and_brain_icon(string host)
    {
        using var fixture = new Fixture();
        await fixture.Db.Database.EnsureCreatedAsync();

        var result = await new TenantQueryService(fixture.Tenants).ResolveByHostAsync(
            new ResolveTenantByHostQuery(host), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(DefaultTenants.ManageId, result.Value!.TenantId);
        Assert.Equal("Lumora Manage", result.Value.Name);
        Assert.Equal("lumora-manage", result.Value.Slug);
        Assert.Equal("localhost", result.Value.PrimaryDomain);
        Assert.Equal(TenantAccessMode.Public, result.Value.AccessMode);
        Assert.Equal(TenantBranding.BrainCircuit, result.Value.IconName);
        var tenant = await fixture.Db.Tenant.SingleAsync();
        Assert.Equal(DefaultTenants.SeedTimestamp, tenant.CreatedAt);
        Assert.Equal(tenant.CreatedAt, tenant.UpdatedAt);
        Assert.Equal(DefaultTenants.ManageDomainId, (await fixture.Db.TenantDomain.SingleAsync()).Id);
        Assert.Empty(await fixture.Db.TenantUser.ToListAsync());
    }

    [Fact]
    public async Task A_new_tenant_answers_on_every_host_name_given_with_the_first_as_primary()
    {
        using var fixture = new Fixture();
        fixture.CreateTenant(TenantAccessMode.Private, "taken.example.test");
        await fixture.Db.SaveChangesAsync();
        CreateTenantRequest Request(params string[] hosts) => new($"Bike rental {Guid.NewGuid():N}", Guid.NewGuid().ToString("N"),
            null, null, TenantAccessMode.Private, HostNames: hosts, PreferredLanguage: "vi");

        var created = await fixture.TenantManagement.CreateAsync(Request("localhost", "Staging.Example.Test"), default);
        var taken = await fixture.TenantManagement.CreateAsync(Request("taken.example.test"), default);
        var twice = await fixture.TenantManagement.CreateAsync(Request("a.example.test", "A.example.test"), default);
        var invalid = await fixture.TenantManagement.CreateAsync(Request("not a host"), default);
        var wrongLanguage = await fixture.TenantManagement.CreateAsync(Request("b.example.test") with { PreferredLanguage = "fr" }, default);

        Assert.True(created.IsSuccess, created.Error?.Message);
        Assert.Equal(["localhost", "staging.example.test"], created.Value!.Domains.Select(domain => domain.HostName));
        Assert.True(created.Value.Domains[0].IsPrimary);
        Assert.False(created.Value.Domains[1].IsPrimary);
        Assert.Equal("vi", created.Value.PreferredLanguage);
        Assert.Equal(TenantErrors.DomainAlreadyExists, taken.Error);
        Assert.False(twice.IsSuccess);
        Assert.False(invalid.IsSuccess);
        Assert.False(wrongLanguage.IsSuccess);
        var listed = (await fixture.TenantManagement.ListAsync(new() { SearchTerm = created.Value.Name }, default)).Value!.Data.Single();
        Assert.Equal(["localhost", "staging.example.test"], listed.HostNames);
    }

    [Fact]
    public void Tenant_branding_preserves_unbranded_and_unstructured_metadata()
    {
        Assert.Null(TenantBranding.GetIconName(null));
        foreach (var json in new[] { "{}", "[]", "null", """{"iconName":null}""", """{"iconName":42}""" })
        {
            using var metadata = JsonDocument.Parse(json);
            Assert.Null(TenantBranding.GetIconName(metadata));
        }
    }

    [Fact]
    public async Task Seeded_manage_tenant_allows_public_signup_and_auto_enrolls_a_verified_user()
    {
        using var fixture = new Fixture();
        await fixture.Db.Database.EnsureCreatedAsync();
        var seededTenant = await fixture.Db.Tenant.SingleAsync();
        Assert.Equal(TenantAccessMode.Public, seededTenant.AccessMode);
        Assert.Equal("Lumora management portal.", seededTenant.Description);
        var user = fixture.CreateUser("manager@example.com", isActive: true, isVerified: true);

        var signup = await fixture.Authentication.GetPublicTenantIdForSignupAsync("localhost:3000", default);
        Assert.True(signup.IsSuccess);
        Assert.Equal(DefaultTenants.ManageId, signup.Value);

        var authenticated = await fixture.Authentication.GetTenantIdForAuthenticatedUserAsync(
            "localhost:3000", user.Id, allowDevelopmentLoopbackFallback: true, default);
        Assert.True(authenticated.IsSuccess);
        Assert.Equal(DefaultTenants.ManageId, authenticated.Value);
        var membership = await fixture.Db.TenantUser.SingleAsync();
        Assert.Equal(TenantUserStatus.Active, membership.Status);
        Assert.True(membership.IsDefault);
        var memberships = await new TenantMembershipService(fixture.TenantUsers)
            .ListActiveByUserIdAsync(user.Id, default);
        Assert.Equal(TenantBranding.BrainCircuit, Assert.Single(memberships).IconName);
    }

    [Fact]
    public async Task Public_tenant_automatically_enrolls_a_verified_user()
    {
        using var fixture = new Fixture();
        var tenant = fixture.CreateTenant(TenantAccessMode.Public, "public.example.com");
        var user = fixture.CreateUser("public@example.com", isActive: true, isVerified: true);

        var result = await fixture.Authentication.GetTenantIdForAuthenticatedUserAsync(
            "public.example.com",
            user.Id,
            allowDevelopmentLoopbackFallback: false,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(tenant.Id, result.Value);
        var membership = await fixture.Db.TenantUser.SingleAsync();
        Assert.Equal(TenantUserStatus.Active, membership.Status);
        Assert.True(membership.IsDefault);
    }

    [Fact]
    public async Task Private_tenant_requires_an_active_membership()
    {
        using var fixture = new Fixture();
        var tenant = fixture.CreateTenant(TenantAccessMode.Private, "private.example.com");
        var user = fixture.CreateUser("member@example.com", isActive: true, isVerified: true);

        var denied = await fixture.Authentication.GetTenantIdForAuthenticatedUserAsync(
            "private.example.com",
            user.Id,
            allowDevelopmentLoopbackFallback: false,
            CancellationToken.None);

        Assert.Equal(TenantErrors.MembershipRequired, denied.Error);

        var added = await fixture.Memberships.AddAsync(
            tenant.Id,
            new AddTenantMemberRequest("MEMBER@example.com"),
            CancellationToken.None);
        Assert.True(added.IsSuccess);
        Assert.Equal(TenantUserStatus.Active, added.Value!.Status);

        var allowed = await fixture.Authentication.GetTenantIdForAuthenticatedUserAsync(
            "private.example.com",
            user.Id,
            allowDevelopmentLoopbackFallback: false,
            CancellationToken.None);

        Assert.True(allowed.IsSuccess);
        Assert.Equal(tenant.Id, allowed.Value);
    }

    [Fact]
    public async Task Requested_tenant_context_is_preserved_when_the_user_is_a_member()
    {
        using var fixture = new Fixture();
        fixture.CreateTenant(TenantAccessMode.Public, "current.example.com");
        var selectedTenant = fixture.CreateTenant(TenantAccessMode.Private, "selected.example.com");
        var user = fixture.CreateUser("member@example.com", isActive: true, isVerified: true);
        var membership = await fixture.Memberships.AddAsync(
            selectedTenant.Id,
            new AddTenantMemberRequest(user.Email),
            CancellationToken.None);
        Assert.True(membership.IsSuccess);

        var result = await fixture.Authentication.GetTenantIdForAuthenticatedUserAsync(
            "current.example.com",
            user.Id,
            allowDevelopmentLoopbackFallback: false,
            CancellationToken.None,
            requestedTenantId: selectedTenant.Id);

        Assert.True(result.IsSuccess);
        Assert.Equal(selectedTenant.Id, result.Value);
    }

    [Fact]
    public async Task Public_signup_creates_an_invite_that_activates_after_verification()
    {
        using var fixture = new Fixture();
        var tenant = fixture.CreateTenant(TenantAccessMode.Public, "signup.example.com");
        var user = fixture.CreateUser("new@example.com", isActive: false, isVerified: false);

        var prepared = await fixture.Authentication.PreparePublicSignupAsync(
            tenant.Id,
            user.Id,
            CancellationToken.None);

        Assert.True(prepared.IsSuccess);
        var invited = await fixture.Db.TenantUser.SingleAsync();
        Assert.Equal(TenantUserStatus.Invited, invited.Status);

        var savedUser = await fixture.Db.User.SingleAsync();
        savedUser.IsActive = true;
        savedUser.IsVerified = true;
        await fixture.Db.SaveChangesAsync();

        var activated = await fixture.Authentication.ActivateInvitedMembershipsAsync(
            user.Id,
            CancellationToken.None);

        Assert.True(activated.IsSuccess);
        var membership = await fixture.Db.TenantUser.SingleAsync();
        Assert.Equal(TenantUserStatus.Active, membership.Status);
        Assert.True(membership.IsDefault);
        Assert.NotNull(membership.JoinedAt);
    }

    [Fact]
    public async Task Removing_primary_domain_deletes_it_and_promotes_an_active_domain()
    {
        using var fixture = new Fixture();
        var tenant = fixture.CreateTenant(
            TenantAccessMode.Public,
            "primary.example.com",
            "secondary.example.com");
        var primaryDomain = tenant.Domains.Single(domain => domain.IsPrimary);

        var result = await fixture.TenantManagement.RemoveDomainAsync(
            tenant.Id,
            primaryDomain.Id,
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        var remainingDomain = await fixture.Db.TenantDomain.SingleAsync();
        Assert.Equal("secondary.example.com", remainingDomain.HostName);
        Assert.True(remainingDomain.IsPrimary);
    }

    // 2026-11-27: the members tab picks accounts instead of typing an email: active, verified accounts not in the tenant.
    [Fact]
    public async Task Member_candidates_are_active_verified_accounts_not_yet_in_the_tenant()
    {
        using var fixture = new Fixture();
        var tenant = fixture.CreateTenant(TenantAccessMode.Private, "candidates.example.com");
        var member = fixture.CreateUser("rider-member@bikerental.example", isActive: true, isVerified: true);
        var removed = fixture.CreateUser("rider-removed@bikerental.example", isActive: true, isVerified: true);
        var fresh = fixture.CreateUser("rider-fresh@bikerental.example", isActive: true, isVerified: true);
        fixture.CreateUser("rider-unverified@bikerental.example", isActive: true, isVerified: false);
        fixture.CreateUser("rider-inactive@bikerental.example", isActive: false, isVerified: true);
        fixture.Db.AddRange(
            new TenantUserEntity { TenantId = tenant.Id, UserId = member.Id, Status = TenantUserStatus.Active },
            new TenantUserEntity { TenantId = tenant.Id, UserId = removed.Id, Status = TenantUserStatus.Removed });
        await fixture.Db.SaveChangesAsync();

        var candidates = (await fixture.Memberships.ListCandidatesAsync(tenant.Id, "RIDER", default)).Value!;
        Assert.Equal([fresh.Email, removed.Email], candidates.Select(candidate => candidate.Email).Order());
        Assert.Equal(TenantErrors.TenantManagementNotFound, (await fixture.Memberships.ListCandidatesAsync(Guid.NewGuid(), null, default)).Error);
    }

    [Fact]
    public async Task Tenant_lists_count_only_verified_active_members_and_page_member_records()
    {
        using var fixture = new Fixture();
        var tenant = fixture.CreateTenant(TenantAccessMode.Private, "members.example.com");
        var activeUser = fixture.CreateUser("active@example.com", isActive: true, isVerified: true);
        var unverifiedUser = fixture.CreateUser("unverified@example.com", isActive: true, isVerified: false);
        var invitedUser = fixture.CreateUser("invited@example.com", isActive: true, isVerified: true);
        fixture.Db.AddRange(
            new TenantUserEntity
            {
                TenantId = tenant.Id,
                UserId = activeUser.Id,
                Status = TenantUserStatus.Active
            },
            new TenantUserEntity
            {
                TenantId = tenant.Id,
                UserId = unverifiedUser.Id,
                Status = TenantUserStatus.Active
            },
            new TenantUserEntity
            {
                TenantId = tenant.Id,
                UserId = invitedUser.Id,
                Status = TenantUserStatus.Invited
            });
        await fixture.Db.SaveChangesAsync();

        var tenantPage = await fixture.TenantManagement.ListAsync(
            new PageQuery { Page = 1, PageSize = 10 },
            CancellationToken.None);
        var memberPage = await fixture.Memberships.ListAsync(
            tenant.Id,
            new PageQuery { Page = 1, PageSize = 1 },
            CancellationToken.None);

        Assert.True(tenantPage.IsSuccess);
        Assert.Equal(1, Assert.Single(tenantPage.Value!.Data).ActiveMemberCount);
        Assert.True(memberPage.IsSuccess);
        Assert.Equal(3, memberPage.Value!.TotalItems);
        Assert.Single(memberPage.Value.Data);
        Assert.Equal(1, memberPage.Value.PageSize);
    }

    private sealed class Fixture : IDisposable
    {
        public TestDb Db { get; } = new(new DbContextOptionsBuilder<CoreTestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

        public TenantRepository Tenants { get; }
        public TenantUserRepository TenantUsers { get; }
        public TestCurrentUser Current { get; } = new();
        public TenantManagementService TenantManagement { get; }
        public TenantMembershipManagementService Memberships { get; }
        public TenantAuthenticationService Authentication { get; }

        public Fixture()
        {
            Tenants = new TenantRepository(Db);
            TenantUsers = new TenantUserRepository(Db);
            var users = new UserRepository(Db, []);
            var unitOfWork = new UnitOfWork(Db);
            Memberships = new TenantMembershipManagementService(
                Tenants,
                TenantUsers,
                users,
                new UserRoleRepository(Db),
                unitOfWork,
                new AddTenantMemberRequestValidator(),
                new UpdateTenantMemberRequestValidator());
            Authentication = new TenantAuthenticationService(
                Tenants,
                new TenantMembershipService(TenantUsers),
                Memberships);
            TenantManagement = new TenantManagementService(
                Tenants,
                TenantUsers,
                Current,
                unitOfWork,
                new CreateTenantRequestValidator(),
                new UpdateTenantRequestValidator(),
                new CreateTenantDomainRequestValidator(),
                new UpdateTenantDomainRequestValidator());
        }

        public TenantEntity CreateTenant(TenantAccessMode accessMode, params string[] hosts)
        {
            var tenant = new TenantEntity
            {
                Name = $"Tenant {Guid.NewGuid():N}",
                Slug = Guid.NewGuid().ToString("N"),
                AccessMode = accessMode,
                IsActive = true
            };
            foreach (var (host, index) in hosts.Select((host, index) => (host, index)))
            {
                tenant.Domains.Add(new TenantDomainEntity
                {
                    TenantId = tenant.Id,
                    HostName = host,
                    IsPrimary = index == 0,
                    IsActive = true
                });
            }

            Db.Add(tenant);
            Db.SaveChanges();
            return tenant;
        }

        public UserEntity CreateUser(string email, bool isActive, bool isVerified)
        {
            var user = new UserEntity
            {
                Email = email,
                IsActive = isActive,
                IsVerified = isVerified
            };
            Db.Add(user);
            Db.SaveChanges();
            return user;
        }

        public void Dispose() => Db.Dispose();
    }

    private sealed class TestDb(DbContextOptions<CoreTestDbContext> options) : CoreTestDbContext(options)
    {
        protected override void ConfigureConventions(ModelConfigurationBuilder builder) =>
            builder.Properties<JsonDocument>().HaveConversion<JsonDocumentConverter>();
    }

    private sealed class JsonDocumentConverter() : ValueConverter<JsonDocument, string>(
        value => value.RootElement.GetRawText(),
        value => JsonDocument.Parse(value, new JsonDocumentOptions()));
}
