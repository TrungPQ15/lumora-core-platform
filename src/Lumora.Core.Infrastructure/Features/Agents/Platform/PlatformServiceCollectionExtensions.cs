using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.AI.Platform.Abstractions.Providers;
using Lumora.AI.Platform.Foundry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using AppFoundryOptions = Lumora.Core.Infrastructure.Features.Agents.Options.MicrosoftFoundryOptions;

namespace Lumora.Core.Infrastructure.Features.Agents.Platform;

public static class PlatformServiceCollectionExtensions
{
    public static IServiceCollection AddLumoraAiPlatform(this IServiceCollection services)
    {
        services.AddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptions<AppFoundryOptions>>().Value;
            return new MicrosoftFoundryOptions
            {
                ProjectEndpoint = options.ProjectEndpoint,
                ProjectName = options.ProjectName,
                NetworkTimeout = options.NetworkTimeoutSeconds is int seconds
                    ? TimeSpan.FromSeconds(seconds)
                    : null,
                MaxRetries = options.MaxRetries,
                Credential = options.Credential,
                ManagedIdentityClientId = options.ManagedIdentityClientId
            };
        });
        services.AddSingleton<MicrosoftFoundryProjectClientProvider>();
        services.AddSingleton<IAgentChatRuntime, MicrosoftFoundryChatRuntime>();
        services.AddSingleton<IProviderGeneratedFileClient, MicrosoftFoundryGeneratedFileClient>();
        services.AddSingleton<IAiRealtimeVoiceRuntime, MicrosoftFoundryRealtimeVoiceRuntime>();
        services.AddSingleton<IFoundryFileSearchClient, MicrosoftFoundryFileSearchClient>();
        return services;
    }
}
