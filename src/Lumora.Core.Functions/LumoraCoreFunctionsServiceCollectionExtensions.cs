using FluentValidation;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Auth.Validators;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Functions.Features.EmailVerification.Services;
using Lumora.Core.Functions.Features.Shared.Constants;
using Lumora.Core.Infrastructure.Features.Agents.Options;
using Lumora.Core.Infrastructure.Features.Agents.Services;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Lumora.Core.Functions;

public static class LumoraCoreFunctionsServiceCollectionExtensions
{
    /// <summary>
    /// Registers what the Lumora Core functions need (email verification, user invitations, agent file
    /// ingestion) with the product's database context. A product's Functions host calls this, then adds
    /// its own functions' services.
    /// </summary>
    public static IServiceCollection AddLumoraCoreFunctions<TDbContext>(
        this IServiceCollection services, IConfiguration configuration)
        where TDbContext : CoreDbContext
    {
        var postgresConnectionString = configuration[ConfigurationKeys.PostgresConnectionString];
        if (string.IsNullOrWhiteSpace(postgresConnectionString))
        {
            throw new InvalidOperationException(
                $"Connection string '{ConfigurationKeys.PostgresConnectionString}' is required.");
        }

        services.AddLumoraDbContext<TDbContext>(options => options.UseNpgsql(postgresConnectionString));
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IUserInvitationRepository, UserInvitationRepository>();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IIngestionJobRepository, IngestionJobRepository>();
        services.AddScoped<IAgentKnowledgeFileRepository, AgentKnowledgeFileRepository>();
        services.AddScoped<IAgentProviderBindingRepository, AgentProviderBindingRepository>();
        services.AddScoped<IFileRepository, FileRepository>();
        services.AddSingleton<IPrivateBlobStorageService>(_ => new PrivateBlobStorageService(configuration));
        // Emails sent from the Functions app read logos from the same public address.
        Lumora.Core.Infrastructure.Features.Branding.PublicBlobStorageService.AddPublicBranding(services, configuration);
        services.Configure<MicrosoftFoundryOptions>(configuration.GetSection(ConfigurationKeys.MicrosoftFoundrySection));
        Lumora.Core.Infrastructure.Features.Agents.Platform.PlatformServiceCollectionExtensions.AddLumoraAiPlatform(services);
        services
            .AddOptions<FoundryFileSearchOptions>()
            .Bind(configuration.GetSection(ConfigurationKeys.MicrosoftFoundryFileSearchSection))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddScoped<IAgentKnowledgeIndexingService, MicrosoftFoundryKnowledgeIndexingService>();
        services
            .AddOptions<Lumora.Core.Infrastructure.Features.EmailTemplates.Services.EmailDeliveryOptions>()
            .Bind(configuration.GetSection(FunctionConfigurationKeys.EmailSection))
            .Validate(options => options.IsConfigured, "Email:SmtpHost and Email:From are required.")
            .ValidateOnStart();
        services.AddScoped<ITenantRepository, TenantRepository>();
        services.AddScoped<IEmailTemplateRepository, EmailTemplateRepository>();
        services.AddScoped<Lumora.Core.Application.Features.EmailTemplates.IEmailTemplateRenderer,
            Lumora.Core.Application.Features.EmailTemplates.EmailTemplateRenderer>();
        services.AddScoped<Lumora.Core.Application.Features.EmailTemplates.IEmailDeliveryService,
            Lumora.Core.Infrastructure.Features.EmailTemplates.Services.SmtpEmailDeliveryService>();
        services.AddScoped<IEmailSettingsRepository, EmailSettingsRepository>();
        services.AddScoped<Lumora.Core.Application.Features.EmailSettings.IEmailLookResolver,
            Lumora.Core.Application.Features.EmailSettings.EmailLookResolver>();
        services.AddScoped<Lumora.Core.Application.Features.EmailSettings.IEmailDispatcher,
            Lumora.Core.Application.Features.EmailSettings.EmailDispatcher>();
        services.AddValidatorsFromAssemblyContaining<EmailVerificationCodeMessageValidator>();
        services.AddScoped<IAiIngestionJobProcessor, AiIngestionJobProcessor>();
        services.AddScoped<IEmailMessageSender, SmtpEmailMessageSender>();
        services.AddScoped<Lumora.Core.Application.Features.Auth.Interfaces.IUserInvitationEmailService,
            Lumora.Core.Application.Features.Auth.Services.UserInvitationEmailService>();
        return services;
    }
}
