using Lumora.Core.Application.Features.Branding;
using Lumora.Core.Infrastructure.Features.Branding;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Api.Features.Branding.Services;

/// <summary>
/// Puts the default logo in the public container once, at start-up, and checks that it can be read without a key.
/// When it cannot (the account forbids anonymous access, or the container is missing and cannot be created), new logos
/// and profile pictures stay in private storage behind the API until the next start, so no image address is broken.
/// </summary>
public sealed class DefaultLogoUploader(IPublicBlobStorageService storage, ILogger<DefaultLogoUploader> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!storage.IsConfigured) return;
        try
        {
            await storage.UploadIfMissingAsync(BrandingImages.DefaultLogoPath, PublicBlobStorageService.DefaultLogo(), "image/png",
                cancellationToken);
            if (await storage.IsPubliclyReadableAsync(BrandingImages.DefaultLogoPath, cancellationToken)) return;
            logger.LogWarning("Operation {Operation} failed. ErrorType={ErrorType}", "ReadDefaultLogo", "NotPubliclyReadable");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Operation {Operation} failed. ErrorType={ErrorType}", "UploadDefaultLogo", exception.GetType().Name);
        }

        BrandingImages.UsePublicBaseUrl(null);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
