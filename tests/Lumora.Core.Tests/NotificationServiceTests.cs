using Lumora.Core.Infrastructure.Persistence;
using System.Reflection;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Notifications.Interfaces;
using Lumora.Core.Application.Features.Notifications.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class NotificationServiceTests
{
    [Fact]
    public async Task List_returns_a_tenant_scoped_page_and_unread_total()
    {
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var pageItem = new NotificationEntity
        {
            UserId = userId,
            TenantId = tenantId,
            Type = NotificationType.Welcome,
            Title = "Welcome to Lumora",
            Body = "Your account is ready.",
        };
        var countCalls = new List<bool>();
        var repository = Stub<INotificationRepository>((method, args) =>
        {
            if (method.Name == nameof(INotificationRepository.CountForUserAsync))
            {
                Assert.Equal(userId, args![0]);
                Assert.Equal(tenantId, args[1]);
                Assert.Equal(cancellation.Token, args[3]);
                var unreadOnly = (bool)args[2]!;
                countCalls.Add(unreadOnly);
                return Task.FromResult(unreadOnly ? 7 : 41);
            }

            if (method.Name == nameof(INotificationRepository.ListForUserAsync))
            {
                Assert.Equal(userId, args![0]);
                Assert.Equal(tenantId, args[1]);
                Assert.False((bool)args[2]!);
                Assert.Equal(2, args[3]);
                Assert.Equal(20, args[4]);
                Assert.Equal(cancellation.Token, args[5]);
                return Task.FromResult(new List<NotificationEntity> { pageItem });
            }

            throw new NotSupportedException(method.Name);
        });
        var service = new NotificationService(
            repository,
            Stub<INotificationPreferenceRepository>((method, _) => throw new NotSupportedException(method.Name)),
            Stub<IUnitOfWork>((method, _) => throw new NotSupportedException(method.Name)));

        var result = await service.ListAsync(
            userId,
            tenantId,
            unreadOnly: false,
            new PageQuery { Page = 2, PageSize = 20 },
            cancellation.Token);

        Assert.True(result.IsSuccess);
        Assert.Equal([false, true], countCalls);
        Assert.Equal(41, result.Value!.TotalCount);
        Assert.Equal(7, result.Value.UnreadCount);
        Assert.Equal(2, result.Value.Page.Page);
        Assert.Equal(3, result.Value.Page.TotalPages);
        Assert.Equal(20, result.Value.Page.PageSize);
        Assert.Equal(41, result.Value.Page.TotalItems);
        Assert.Equal(pageItem.Id, Assert.Single(result.Value.Page.Data).Id);
    }

    [Fact]
    public async Task CreateWelcome_persists_a_tenant_scoped_unread_notification()
    {
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        NotificationEntity? created = null;
        var saved = 0;
        var repository = Stub<INotificationRepository>((method, args) =>
        {
            Assert.Equal(nameof(INotificationRepository.AddAsync), method.Name);
            created = Assert.IsType<NotificationEntity>(args![0]);
            Assert.Equal(cancellation.Token, args[1]);
            return Task.CompletedTask;
        });
        var unitOfWork = Stub<IUnitOfWork>((method, args) =>
        {
            Assert.Equal(nameof(IUnitOfWork.SaveChangesAsync), method.Name);
            Assert.Equal(cancellation.Token, args![0]);
            saved++;
            return Task.FromResult(1);
        });
        var service = new NotificationService(
            repository,
            Stub<INotificationPreferenceRepository>((method, _) => throw new NotSupportedException(method.Name)),
            unitOfWork);

        var result = await service.CreateWelcomeAsync(userId, tenantId, cancellation.Token);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, saved);
        Assert.NotNull(created);
        Assert.Equal(userId, created.UserId);
        Assert.Equal(tenantId, created.TenantId);
        Assert.Equal(NotificationType.Welcome, created.Type);
        Assert.False(created.IsRead);
        Assert.False(string.IsNullOrWhiteSpace(created.Title));
        Assert.False(string.IsNullOrWhiteSpace(created.Body));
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

        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            InvokeHandler(method!, args);
    }
}
