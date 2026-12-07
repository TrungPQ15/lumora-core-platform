using System.Reflection;
using FluentValidation;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Auth.Messages;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Application.Features.Auth.Validators;
using Lumora.Core.Infrastructure.Features.Shared.Messaging;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class LocalEmailVerificationHandlerTests
{
    private static readonly EmailVerificationCodeMessage Message =
        new("learner@example.com", "123456", new DateTime(2099, 1, 2, 3, 4, 0, DateTimeKind.Utc));

    [Fact]
    public async Task Sends_the_verification_template_through_the_dispatcher()
    {
        object?[]? sent = null;
        var handler = Handler(args => { sent = args; return new EmailDispatchResult(EmailDispatchOutcome.Sent); });

        await handler.HandleAsync(Body(Message), default);

        Assert.Equal(ServiceBusQueueNames.EmailVerification, handler.QueueName);
        Assert.Equal(EmailTemplateCatalog.EmailVerification, sent![0]);
        Assert.Null(sent[1]);
        Assert.Equal("learner@example.com", sent[2]);
        var values = Assert.IsAssignableFrom<IReadOnlyDictionary<string, string>>(sent[3]);
        Assert.Equal("123456", values["code"]);
        Assert.Equal("2099-01-02 03:04 UTC", values["expires_at"]);
    }

    [Fact]
    public async Task Missing_smtp_settings_are_final_but_connection_failures_are_retried()
    {
        await Handler(_ => new EmailDispatchResult(EmailDispatchOutcome.Skipped, EmailDeliveryReasons.NotConfigured))
            .HandleAsync(Body(Message), default);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Handler(_ => new EmailDispatchResult(EmailDispatchOutcome.Failed, EmailDeliveryReasons.SmtpError, "timeout"))
                .HandleAsync(Body(Message), default));
        await Assert.ThrowsAsync<EmailRateLimitedException>(() =>
            Handler(_ => new EmailDispatchResult(EmailDispatchOutcome.RateLimited))
                .HandleAsync(Body(Message), default));
    }

    [Fact]
    public async Task Invalid_messages_are_rejected_before_sending()
    {
        var called = false;
        var handler = Handler(_ => { called = true; return new EmailDispatchResult(EmailDispatchOutcome.Sent); });

        await Assert.ThrowsAsync<ValidationException>(() =>
            handler.HandleAsync(Body(Message with { Code = "12" }), default));
        Assert.False(called);
    }

    private static BinaryData Body(EmailVerificationCodeMessage message) =>
        BinaryData.FromObjectAsJson(message, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

    private static LocalEmailVerificationHandler Handler(Func<object?[]?, EmailDispatchResult> send)
    {
        var dispatcher = DispatchProxy.Create<IEmailDispatcher, Stub>();
        ((Stub)(object)dispatcher).Handler = (method, args) =>
        {
            Assert.Equal(nameof(IEmailDispatcher.SendAsync), method.Name);
            return Task.FromResult(send(args));
        };
        return new LocalEmailVerificationHandler(dispatcher, new EmailVerificationCodeMessageValidator());
    }

    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args);
    }
}
