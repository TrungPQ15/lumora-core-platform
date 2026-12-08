using Lumora.Core.Application.Features.Branding;
using Lumora.Core.Infrastructure.Features.Branding;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Api.Features.Branding.Services;

/// <summary>Puts the default logo in the public container once, at start-up; a failure is logged and retried next start.</summary>
public sealed class DefaultLogoUploader(IPublicBlobStorageService storage, ILogger<DefaultLogoUploader> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!storage.IsConfigured) return;
        try
        {
            await storage.UploadIfMissingAsync(BrandingImages.DefaultLogoPath, PublicBlobStorageService.DefaultLogo(), "image/png",
                cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Operation {Operation} failed. ErrorType={ErrorType}", "UploadDefaultLogo", exception.GetType().Name);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
