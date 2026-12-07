using Lumora.Core.Api.Features.Shared.Services;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Infrastructure.Features.Agents.Options;
using Lumora.Core.Infrastructure.Features.Agents.Services;
using Lumora.Core.Infrastructure.Features.Shared.Messaging;

namespace Lumora.Core.Api.Startup;

public static class MessagingExtensions
{
    // Registers the queue publisher selected by Messaging:Transport (ServiceBus by default).
    public static IServiceCollection AddQueueMessaging(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        // Background work (owner, 2026-11-25): announced by messages, consumed by this API on either transport.
        services.AddSingleton<Lumora.Core.Application.Common.BackgroundWork.IBackgroundWorkSignal, Lumora.Core.Application.Common.BackgroundWork.BackgroundWorkSignal>();
        services.AddScoped<Lumora.Core.Application.Common.BackgroundWork.BackgroundWorkRunner>();
        var transport = configuration[ConfigurationKeys.MessagingTransport];
        if (string.IsNullOrWhiteSpace(transport) ||
            string.Equals(transport, MessagingTransports.ServiceBus, StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IQueueMessagePublisher>(serviceProvider => new ServiceBusMessagePublisher(
                configuration,
                serviceProvider.GetRequiredService<ILogger<ServiceBusMessagePublisher>>()));
            services.AddHostedService<ServiceBusQueueConsumer>();
            return services;
        }

        if (!string.Equals(transport, MessagingTransports.Local, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Configuration value '{ConfigurationKeys.MessagingTransport}' must be " +
                $"'{MessagingTransports.ServiceBus}' or '{MessagingTransports.Local}'.");
        if (!environment.IsDevelopment())
            throw new InvalidOperationException(
                $"The '{MessagingTransports.Local}' message transport is for development only.");

        // Queues listed here must have a registered ILocalQueueMessageHandler.
        // The Function queues have local handlers; background-work queues are added from their registrations (products too).
        services.AddSingleton(provider => new LocalMessageQueue([ServiceBusQueueNames.AiAgentFileIngest, ServiceBusQueueNames.EmailVerification,
            ServiceBusQueueNames.UserInvitations,
            .. provider.GetServices<Lumora.Core.Application.Common.BackgroundWork.BackgroundWorkRegistration>().Select(item => item.Queue)]));
        services.AddSingleton<IQueueMessagePublisher, LocalQueueMessagePublisher>();
        services.AddScoped<ILocalQueueMessageHandler, LocalAgentFileIngestHandler>();
        services.AddScoped<ILocalQueueMessageHandler, LocalEmailVerificationHandler>();
        services.AddScoped<ILocalQueueMessageHandler, LocalUserInvitationHandler>();
        services.AddScoped<IAiIngestionJobProcessor, AiIngestionJobProcessor>();
        services.AddScoped<IAgentKnowledgeIndexingService, MicrosoftFoundryKnowledgeIndexingService>();
        services
            .AddOptions<FoundryFileSearchOptions>()
            .Bind(configuration.GetSection(ConfigurationKeys.MicrosoftFoundryFileSearchSection))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddHostedService<LocalQueueWorker>();
        return services;
    }

}
