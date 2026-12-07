using Azure.Identity;
using Lumora.Core.Application.Common.Constants;

namespace Lumora.Core.Api.Extensions;

public static class KeyVaultExtensions
{
    public static WebApplicationBuilder AddAzureKeyVault(this WebApplicationBuilder builder)
    {
        var keyVaultUri = builder.Configuration[ConfigurationKeys.KeyVaultUri];

        if (!string.IsNullOrWhiteSpace(keyVaultUri))
        {
            builder.Configuration.AddAzureKeyVault(
                new Uri(keyVaultUri),
                new DefaultAzureCredential());
        }

        return builder;
    }
}
