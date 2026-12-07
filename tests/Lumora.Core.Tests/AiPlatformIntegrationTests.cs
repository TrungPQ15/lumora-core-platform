using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.AI.Platform.Abstractions.Providers;
using Lumora.AI.Platform.Testing;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Infrastructure.Features.Agents.Options;
using Lumora.Core.Infrastructure.Features.Agents.Platform;
using Lumora.Core.Infrastructure.Features.Agents.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class AiPlatformIntegrationTests
{
    [Fact]
    public async Task Existing_chat_facade_consumes_platform_runtime_without_azure()
    {
        var facade = new MicrosoftFoundryAgentChatProviderService(new FakeChatRuntime());
        var result = await facade.SendMessageAsync(new AgentChatProviderRequest(
            "fake-model", "hello", "existing-conversation"), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("existing-conversation", result.Value!.ProviderConversationId);
        Assert.Equal("Fake response: hello", result.Value.AssistantMessage);
    }

    [Fact]
    public void Host_registration_resolves_foundry_ports_without_database_or_network()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<MicrosoftFoundryOptions>(_ => { });
        services.AddLumoraAiPlatform();
        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IFoundryFileSearchClient>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAgentChatRuntime>());
        Assert.Same(
            provider.GetRequiredService<Lumora.AI.Platform.Foundry.MicrosoftFoundryProjectClientProvider>(),
            scope.ServiceProvider.GetRequiredService<Lumora.AI.Platform.Foundry.MicrosoftFoundryProjectClientProvider>());
    }

    [Fact]
    public void Foundry_settings_from_configuration_reach_the_platform_client()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["MicrosoftFoundry:ProjectEndpoint"] = "https://example.services.ai.azure.com/api/projects/test",
                ["MicrosoftFoundry:Credential"] = "Developer",
                ["MicrosoftFoundry:ManagedIdentityClientId"] = "00000000-0000-0000-0000-000000000001",
                ["MicrosoftFoundry:NetworkTimeoutSeconds"] = "45",
                ["MicrosoftFoundry:MaxRetries"] = "2"
            }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<MicrosoftFoundryOptions>(configuration.GetSection("MicrosoftFoundry"));
        services.AddLumoraAiPlatform();
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<Lumora.AI.Platform.Foundry.MicrosoftFoundryOptions>();
        Assert.Equal(Lumora.AI.Platform.Foundry.FoundryCredentialKind.Developer, options.Credential);
        Assert.Equal("00000000-0000-0000-0000-000000000001", options.ManagedIdentityClientId);
        Assert.Equal((TimeSpan.FromSeconds(45), 2), (options.NetworkTimeout!.Value, options.MaxRetries!.Value));
    }
}
