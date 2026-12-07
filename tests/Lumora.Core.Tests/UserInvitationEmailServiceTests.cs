using System.Reflection;
using Lumora.Core.Application.Features.Auth.Messages;
using Lumora.Core.Application.Features.Auth.Services;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class UserInvitationEmailServiceTests
{
    private const string Token = "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789";

    [Fact]
    public async Task Sends_the_invitation_with_the_token_in_the_url_fragment()
    {
        var invitation = Invitation();
        object?[]? sent = null;
        var service = Service(invitation, args => { sent = args; return new EmailDispatchResult(EmailDispatchOutcome.Sent); });

        await service.SendAsync(new UserInvitationEmailMessage(invitation.Id, Token), default);

        Assert.Equal(EmailTemplateCatalog.UserInvited, sent![0]);
        Assert.Equal(invitation.TenantId, sent[1]);
        Assert.Equal("invitee@example.com", sent[2]);
        var values = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(sent[3]);
        Assert.Equal($"http://localhost:3000/accept-invitation#token={Token}", values["accept_url"]);
        Assert.Equal("Bike Rental", values["workspace_name"]);
    }

    [Theory]
    [InlineData("accepted")]
    [InlineData("expired")]
    [InlineData("inactive")]
    [InlineData("replaced")]
    public async Task Obsolete_invitations_are_not_sent(string scenario)
    {
        var invitation = Invitation();
        if (scenario == "accepted") invitation.AcceptedAt = DateTime.UtcNow;
        if (scenario == "expired") invitation.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        if (scenario == "inactive") invitation.Tenant.IsActive = false;
        var messageId = scenario == "replaced" ? Guid.NewGuid() : invitation.Id;
        var sent = false;
        var service = Service(invitation, _ => { sent = true; return new EmailDispatchResult(EmailDispatchOutcome.Sent); });

        await service.SendAsync(new UserInvitationEmailMessage(messageId, Token), default);

        Assert.False(sent);
    }

    [Fact]
    public async Task Connection_failures_are_retried()
    {
        var invitation = Invitation();
        var service = Service(invitation, _ => new EmailDispatchResult(EmailDispatchOutcome.Failed, EmailDeliveryReasons.SmtpError, "timeout"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SendAsync(new UserInvitationEmailMessage(invitation.Id, Token), default));
    }

    private static UserInvitationEntity Invitation()
    {
        var tenant = new TenantEntity { Name = "bike-rental", DisplayName = "Bike Rental", IsActive = true };
        return new UserInvitationEntity
        {
            TenantId = tenant.Id,
            Tenant = tenant,
            Email = "invitee@example.com",
            TokenHash = UserInvitationService.HashToken(Token),
            PortalOrigin = "http://localhost:3000",
            ExpiresAt = DateTime.UtcNow.AddHours(48)
        };
    }

    private static UserInvitationEmailService Service(UserInvitationEntity invitation, Func<object?[]?, EmailDispatchResult> send)
    {
        var repository = Stub<IUserInvitationRepository>((method, args) =>
        {
            Assert.Equal(nameof(IUserInvitationRepository.FindByHashAsync), method.Name);
            return Task.FromResult<UserInvitationEntity?>((string)args![0]! == invitation.TokenHash ? invitation : null);
        });
        var dispatcher = Stub<IEmailDispatcher>((_, args) => Task.FromResult(send(args)));
        return new UserInvitationEmailService(repository, dispatcher, TimeProvider.System, NullLogger<UserInvitationEmailService>.Instance);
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
