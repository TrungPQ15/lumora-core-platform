using Lumora.Core.Infrastructure.Persistence;
using System.Reflection;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Notifications.Interfaces;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Features.Tenants.Services;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Interfaces;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class PublicTenantSignupTests
{
    [Theory]
    [InlineData("success")]
    [InlineData("duplicate")]
    [InlineData("membership")]
    [InlineData("verification")]
    [InlineData("publisher")]
    [InlineData("canceled")]
    public async Task Signup_commits_only_after_membership_and_verification_succeed(string scenario)
    {
        var events = new List<string>();
        var welcomeCalls = 0;
        var tenantId = Guid.NewGuid();
        var user = new UserResponse("synthetic@example.com", "Test", "User", Guid.NewGuid());
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var users = Stub<IUserService>((method, args) =>
        {
            Assert.Equal(token, args![^1]);
            events.Add(method.Name);
            return method.Name switch
            {
                nameof(IUserService.AddAsync) => Task.FromResult(scenario == "duplicate"
                    ? Result<UserResponse>.Failure(AuthErrors.EmailAlreadyExists)
                    : Result<UserResponse>.Success(user)),
                nameof(IUserService.SendVerificationCodeAsync) => Verify((string)args[0]!),
                _ => throw new InvalidOperationException(method.Name)
            };
        });
        Task<Result<EmailVerificationResponse>> Verify(string email)
        {
            Assert.Equal(user.Email, email);
            if (scenario == "publisher")
                throw new InvalidOperationException("Synthetic queue publication failure.");
            if (scenario == "canceled")
                throw new OperationCanceledException(token);
            return Task.FromResult(scenario == "verification"
                ? Result<EmailVerificationResponse>.Failure(AuthErrors.EmailAlreadyExists)
                : Result<EmailVerificationResponse>.Success(
                    new EmailVerificationResponse(email, DateTime.UtcNow.AddMinutes(10), 60)));
        }
        var tenants = Stub<ITenantAuthenticationService>((method, args) =>
        {
            Assert.Equal(nameof(ITenantAuthenticationService.PreparePublicSignupAsync), method.Name);
            Assert.Equal(tenantId, args![0]);
            Assert.Equal(user.Id, args[1]);
            Assert.Equal(token, args[2]);
            events.Add("Membership");
            return Task.FromResult(scenario == "membership"
                ? Result.Failure(AuthErrors.EmailAlreadyExists)
                : Result.Success());
        });
        var unit = Stub<IUnitOfWork>((method, args) =>
        {
            Assert.Equal(nameof(IUnitOfWork.BeginTransactionAsync), method.Name);
            Assert.Equal(token, args![0]);
            events.Add("Begin");
            return Task.FromResult<IUnitOfWorkTransaction>(new Transaction(events, token));
        });
        var notifications = Stub<INotificationService>((method, args) =>
        {
            Assert.Equal(nameof(INotificationService.CreateWelcomeAsync), method.Name);
            Assert.Equal(user.Id, args![0]);
            Assert.Equal(tenantId, args[1]);
            Assert.Equal(token, args[2]);
            Assert.DoesNotContain("Commit", events);
            welcomeCalls++;
            return Task.FromResult(Result.Success());
        });
        var service = new PublicTenantSignupService(users, tenants, notifications, unit);
        var request = new UserRequest(user.Email, "Test", "User", "Synthetic-only-123!");
        if (scenario == "publisher")
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SignupAsync(tenantId, request, token));
        else if (scenario == "canceled")
            await Assert.ThrowsAsync<OperationCanceledException>(() => service.SignupAsync(tenantId, request, token));
        else
            Assert.Equal(scenario == "success", (await service.SignupAsync(tenantId, request, token)).IsSuccess);

        var expected = new List<string> { "Begin", nameof(IUserService.AddAsync) };
        if (scenario != "duplicate") expected.Add("Membership");
        if (scenario is not ("duplicate" or "membership")) expected.Add(nameof(IUserService.SendVerificationCodeAsync));
        if (scenario == "success") expected.Add("Commit");
        expected.Add("Dispose");
        Assert.Equal(expected, events);
        Assert.Equal(scenario is "duplicate" or "membership" ? 0 : 1, welcomeCalls);
    }

    [Fact]
    public async Task Signup_creates_welcome_notification_before_commit()
    {
        var events = new List<string>();
        var tenantId = Guid.NewGuid();
        var user = new UserResponse("welcome@example.com", "New", "Learner", Guid.NewGuid());
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var users = Stub<IUserService>((method, args) =>
        {
            Assert.Equal(token, args![^1]);
            if (method.Name == nameof(IUserService.SendVerificationCodeAsync))
            {
                Assert.Equal(user.Email, args[0]);
                events.Add("Verify");
                return Task.FromResult(Result<EmailVerificationResponse>.Success(
                    new EmailVerificationResponse(user.Email, DateTime.UtcNow.AddMinutes(10), 60)));
            }
            Assert.Equal(nameof(IUserService.AddAsync), method.Name);
            events.Add("AddAsync");
            return Task.FromResult(Result<UserResponse>.Success(user));
        });
        var tenants = Stub<ITenantAuthenticationService>((method, args) =>
        {
            Assert.Equal(nameof(ITenantAuthenticationService.PreparePublicSignupAsync), method.Name);
            Assert.Equal(tenantId, args![0]);
            Assert.Equal(user.Id, args[1]);
            Assert.Equal(token, args[2]);
            events.Add("Membership");
            return Task.FromResult(Result.Success());
        });
        var notifications = Stub<INotificationService>((method, args) =>
        {
            Assert.Equal(nameof(INotificationService.CreateWelcomeAsync), method.Name);
            Assert.Equal(user.Id, args![0]);
            Assert.Equal(tenantId, args[1]);
            Assert.Equal(token, args[2]);
            Assert.DoesNotContain("Commit", events);
            events.Add("Welcome");
            return Task.FromResult(Result.Success());
        });
        var unit = Stub<IUnitOfWork>((method, args) =>
        {
            Assert.Equal(nameof(IUnitOfWork.BeginTransactionAsync), method.Name);
            Assert.Equal(token, args![0]);
            events.Add("Begin");
            return Task.FromResult<IUnitOfWorkTransaction>(new Transaction(events, token));
        });
        var service = new PublicTenantSignupService(users, tenants, notifications, unit);

        var result = await service.SignupAsync(
            tenantId,
            new UserRequest(user.Email, "New", "Learner", "Synthetic-only-123!"),
            token);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            new[] { "Begin", "AddAsync", "Membership", "Welcome", "Verify", "Commit", "Dispose" },
            events);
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

    private sealed class Transaction(List<string> events, CancellationToken token) : IUnitOfWorkTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken = default)
        {
            Assert.Equal(token, cancellationToken);
            events.Add("Commit");
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync()
        {
            events.Add("Dispose");
            return ValueTask.CompletedTask;
        }
    }
}
