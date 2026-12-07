using System.Reflection;
using System.Security.Claims;
using Lumora.Core.Api.Features.Auth.ExternalSignIn;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Auth;
using Lumora.Core.Application.Features.Auth.Contracts;
using Lumora.Core.Application.Features.Auth.Errors;
using Lumora.Core.Application.Features.Auth.Services;
using Lumora.Core.Application.Features.Notifications.Interfaces;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class ExternalSignInTests
{
    private const string Verifier = "synthetic-verifier-0123456789-abcdefghijklmnopqrstuvwxyz";

    [Fact]
    public void Ticket_opens_once_and_only_with_the_matching_verifier_and_mode()
    {
        var tickets = Protector();
        var sealedTicket = tickets.Protect(Ticket(ExternalSignInModes.SignIn));

        Assert.Null(tickets.Open(sealedTicket, Verifier + "x", ExternalSignInModes.SignIn));
        Assert.Null(tickets.Open(sealedTicket, Verifier, ExternalSignInModes.Link));
        Assert.Null(tickets.Open(sealedTicket[..^4] + "AAAA", Verifier, ExternalSignInModes.SignIn));
        var opened = tickets.Open(sealedTicket, Verifier, ExternalSignInModes.SignIn);
        Assert.NotNull(opened);
        Assert.Equal("google-subject", opened.Login.ProviderUserId);
        Assert.Null(tickets.Open(sealedTicket, Verifier, ExternalSignInModes.SignIn));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("short", false)]
    [InlineData("synthetic-verifier-0123456789-abcdefghijklmnopqrstuvwxyz", true)]
    [InlineData("synthetic verifier with spaces 0123456789 abcdefghijklmnop", false)]
    public void Verifier_follows_rfc_7636(string? verifier, bool expected) =>
        Assert.Equal(expected, ExternalSignInTicketProtector.IsValidVerifier(verifier));

    [Theory]
    [InlineData("http://localhost:3000/login", true)]
    [InlineData("http://LOCALHOST:3000/settings?section=security", true)]
    [InlineData("http://localhost:3001/login", false)]
    [InlineData("https://evil.example.com/login", false)]
    [InlineData("http://user@localhost:3000/login", false)]
    [InlineData("http://localhost:3000/login#ticket=x", false)]
    [InlineData("lumoralanguage://auth/external", true)]
    [InlineData("lumoralanguage://auth/other", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("/login", false)]
    public void Return_urls_are_limited_to_cors_origins_and_configured_deep_links(string returnUrl, bool expected)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Cors:AllowedOrigins:0"] = "http://localhost:3000" })
            .Build();
        var validator = new ExternalReturnUrlValidator(configuration, Options.Create(new ExternalAuthOptions
        {
            AllowedReturnUrls = ["lumoralanguage://auth/external"]
        }));

        Assert.Equal(expected, validator.IsAllowed(returnUrl));
    }

    [Theory]
    [InlineData(ExternalLoginProviders.Google, "true", true)]
    [InlineData(ExternalLoginProviders.Google, "false", false)]
    [InlineData(ExternalLoginProviders.Google, null, false)]
    [InlineData(ExternalLoginProviders.Facebook, "true", false)]
    [InlineData(ExternalLoginProviders.Microsoft, "true", false)]
    public void Only_google_vouches_for_emails(string provider, string? claim, bool expected)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, "subject"),
            new(ClaimTypes.Email, "person@example.com")
        };
        if (claim is not null) claims.Add(new Claim(ExternalLoginClaims.EmailVerified, claim));

        var login = ExternalLoginClaims.Read(provider, new ClaimsPrincipal(new ClaimsIdentity(claims, "test")));

        Assert.Equal(expected, login!.EmailVerified);
    }

    [Fact]
    public void Identity_without_subject_is_rejected() =>
        Assert.Null(ExternalLoginClaims.Read(ExternalLoginProviders.Google, new ClaimsPrincipal(new ClaimsIdentity())));

    [Fact]
    public async Task Linked_identity_signs_in_as_its_user()
    {
        using var fixture = new Fixture();
        var user = await fixture.AddUserAsync("linked@example.com", verified: true);
        await fixture.AddLinkAsync(user.Id, ExternalLoginProviders.Google, "google-subject");

        var result = await fixture.Service.SignInAsync(Login("someone-else@example.com", verified: false), "localhost", default);

        Assert.True(result.IsSuccess);
        Assert.Equal(user.Id, result.Value!.User!.Id);
    }

    [Fact]
    public async Task Verified_email_links_and_unverified_local_password_is_removed()
    {
        using var fixture = new Fixture();
        var user = await fixture.AddUserAsync("claim@example.com", verified: false, passwordHash: "unproven");

        var result = await fixture.Service.SignInAsync(Login("CLAIM@example.com", verified: true), "localhost", default);

        Assert.True(result.IsSuccess);
        Assert.Equal(user.Id, result.Value!.User!.Id);
        var stored = await fixture.Db.User.AsNoTracking().SingleAsync(entity => entity.Id == user.Id);
        Assert.True(stored.IsVerified && stored.IsActive);
        Assert.Null(stored.PasswordHash);
        Assert.Equal(1, await fixture.Db.UserProvider.CountAsync(link => link.UserId == user.Id));
        Assert.Contains(nameof(ITenantAuthenticationService.ActivateInvitedMembershipsAsync), fixture.Calls);
    }

    [Fact]
    public async Task Unverified_email_never_links_to_an_existing_account()
    {
        using var fixture = new Fixture();
        await fixture.AddUserAsync("victim@example.com", verified: true, passwordHash: "hash");

        var result = await fixture.Service.SignInAsync(
            Login("victim@example.com", verified: false, provider: ExternalLoginProviders.Microsoft), "localhost", default);

        Assert.Equal(ExternalLoginErrors.EmailNotVerified, result.Error);
        Assert.Equal(0, await fixture.Db.UserProvider.CountAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task New_person_gets_an_account_and_unverified_email_waits_for_the_code(bool verified)
    {
        using var fixture = new Fixture();

        var result = await fixture.Service.SignInAsync(Login("new@example.com", verified), "localhost", default);

        Assert.True(result.IsSuccess);
        var stored = await fixture.Db.User.AsNoTracking().SingleAsync(entity => entity.Email == "new@example.com");
        Assert.Equal(verified, stored.IsVerified);
        Assert.Equal(verified, stored.IsActive);
        Assert.Null(stored.PasswordHash);
        Assert.Equal("Synthetic", stored.FirstName);
        Assert.Equal(verified ? null : "new@example.com", result.Value!.EmailToVerify);
        Assert.Contains(nameof(ITenantAuthenticationService.PreparePublicSignupAsync), fixture.Calls);
        Assert.Contains(nameof(INotificationService.CreateWelcomeAsync), fixture.Calls);
        Assert.Equal(!verified, fixture.Calls.Contains(nameof(IUserService.SendVerificationCodeAsync)));
    }

    [Fact]
    public async Task Missing_email_is_refused()
    {
        using var fixture = new Fixture();

        var result = await fixture.Service.SignInAsync(Login(null, verified: false), "localhost", default);

        Assert.Equal(ExternalLoginErrors.EmailMissing, result.Error);
    }

    [Fact]
    public async Task Link_refuses_an_identity_owned_by_someone_else_and_a_second_account_of_one_provider()
    {
        using var fixture = new Fixture();
        var owner = await fixture.AddUserAsync("owner@example.com", verified: true);
        var other = await fixture.AddUserAsync("other@example.com", verified: true);
        await fixture.AddLinkAsync(owner.Id, ExternalLoginProviders.Google, "google-subject");

        Assert.Equal(ExternalLoginErrors.LinkedElsewhere,
            (await fixture.Service.LinkAsync(other.Id, Login("x@example.com", true), default)).Error);
        Assert.Equal(ExternalLoginErrors.ProviderAlreadyLinked,
            (await fixture.Service.LinkAsync(owner.Id, Login("x@example.com", true) with { ProviderUserId = "second" }, default)).Error);

        var linked = await fixture.Service.LinkAsync(other.Id,
            Login("other@example.com", false, ExternalLoginProviders.Facebook), default);
        Assert.True(linked.IsSuccess);
        Assert.Equal(ExternalLoginProviders.Facebook, Assert.Single(linked.Value!.Logins).Provider);
    }

    [Fact]
    public async Task Unlink_keeps_at_least_one_way_to_sign_in()
    {
        using var fixture = new Fixture();
        var user = await fixture.AddUserAsync("social@example.com", verified: true);
        await fixture.AddLinkAsync(user.Id, ExternalLoginProviders.Google, "google-subject");

        Assert.Equal(ExternalLoginErrors.LastSignInMethod,
            (await fixture.Service.UnlinkAsync(user.Id, ExternalLoginProviders.Google, default)).Error);

        await fixture.AddLinkAsync(user.Id, ExternalLoginProviders.Microsoft, "microsoft-subject");
        var result = await fixture.Service.UnlinkAsync(user.Id, ExternalLoginProviders.Google, default);
        Assert.True(result.IsSuccess);
        Assert.False(result.Value!.HasPassword);
        Assert.Equal(ExternalLoginProviders.Microsoft, Assert.Single(result.Value.Logins).Provider);
    }

    private static ExternalSignInTicketProtector Protector() =>
        new(new EphemeralDataProtectionProvider(), new MemoryCache(new MemoryCacheOptions()));

    private static ExternalSignInTicket Ticket(string mode) => new(
        Guid.NewGuid().ToString("N"), mode, null, ExternalSignInTicketProtector.ChallengeFor(Verifier),
        Login("person@example.com", verified: true));

    private static ExternalLoginInfo Login(string? email, bool verified, string provider = ExternalLoginProviders.Google) =>
        new(provider, provider == ExternalLoginProviders.Google ? "google-subject" : provider + "-subject",
            email, verified, "Synthetic", "Person", "Synthetic Person");

    private sealed class Fixture : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create(ignoreTransactions: true);
        public List<string> Calls { get; } = [];
        public ExternalLoginService Service { get; }

        public Fixture()
        {
            var users = new UserRepository(Db, []);
            var userService = Stub<IUserService>((method, args) =>
            {
                Calls.Add(method.Name);
                return method.Name switch
                {
                    nameof(IUserService.AddAsync) => AddFromRequestAsync((UserRequest)args![0]!),
                    nameof(IUserService.SendVerificationCodeAsync) => Task.FromResult(Result<EmailVerificationResponse>.Success(
                        new EmailVerificationResponse((string)args![0]!, DateTime.UtcNow.AddMinutes(10), 60))),
                    _ => throw new InvalidOperationException(method.Name)
                };
            });
            var tenants = Stub<ITenantAuthenticationService>((method, _) =>
            {
                Calls.Add(method.Name);
                return method.Name == nameof(ITenantAuthenticationService.GetPublicTenantIdForSignupAsync)
                    ? Task.FromResult(Result<Guid>.Success(Guid.NewGuid()))
                    : Task.FromResult(Result.Success());
            });
            var notifications = Stub<INotificationService>((method, _) =>
            {
                Calls.Add(method.Name);
                return Task.FromResult(Result.Success());
            });
            Service = new ExternalLoginService(
                new UserProviderRepository(Db), users, userService, tenants, notifications, new UnitOfWork(Db), TimeProvider.System);
        }

        public async Task<UserEntity> AddUserAsync(string email, bool verified, string? passwordHash = null)
        {
            var user = new UserEntity { Email = email, IsVerified = verified, IsActive = verified, PasswordHash = passwordHash };
            Db.User.Add(user);
            await Db.SaveChangesAsync();
            return user;
        }

        public async Task AddLinkAsync(Guid userId, string provider, string subject)
        {
            Db.UserProvider.Add(new UserProviderEntity { UserId = userId, Provider = provider, ProviderUserId = subject });
            await Db.SaveChangesAsync();
        }

        private async Task<Result<UserResponse>> AddFromRequestAsync(UserRequest request)
        {
            var user = new UserEntity { Email = request.Email, FirstName = request.FirstName, LastName = request.LastName };
            Db.User.Add(user);
            await Db.SaveChangesAsync();
            return Result<UserResponse>.Success(new UserResponse(user.Email, user.FirstName, user.LastName, user.Id));
        }

        public void Dispose() => Db.Dispose();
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
