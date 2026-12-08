using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Files;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Branding;

public sealed record BrandingImageContent(Stream Content, string ContentType, string Version);

public static class BrandingImageErrors
{
    public static readonly AppError NotFound = new("BRANDING_IMAGE_NOT_FOUND", "The image was not found.", ErrorType.NotFound);
    public static readonly AppError Empty = new("BRANDING_IMAGE_EMPTY", "Choose an image file.", ErrorType.Validation);
    public static readonly AppError TooLarge = new("BRANDING_IMAGE_TOO_LARGE", "Images can be at most 1 MB.", ErrorType.Validation);
    public static readonly AppError UnsupportedFormat = new("BRANDING_IMAGE_UNSUPPORTED_FORMAT",
        "Use a PNG, JPEG or WebP image.", ErrorType.Validation);
}

public interface IBrandingImageService
{
    Task<Result<string>> SetTenantLogoAsync(Guid tenantId, byte[] bytes, CancellationToken cancellationToken);
    Task<Result> RemoveTenantLogoAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<Result<BrandingImageContent>> OpenTenantLogoAsync(Guid tenantId, string? version, CancellationToken cancellationToken);
    Task<Result<string>> SetUserAvatarAsync(Guid userId, byte[] bytes, CancellationToken cancellationToken);
    Task<Result> RemoveUserAvatarAsync(Guid userId, CancellationToken cancellationToken);
    Task<Result<BrandingImageContent>> OpenUserAvatarAsync(Guid userId, string? version, CancellationToken cancellationToken);
}

/// <summary>
/// Tenant logos and user avatars. Each upload is a new blob with a new image id; the record moves to it, so an image URL
/// (which carries the id) always shows the same bytes. With public storage configured (2026-12-08) new images go to the
/// public container and are read straight from it; a replaced logo stays there so emails already sent still show it,
/// while a replaced picture, a removed image and any image left in the private container are deleted.
/// </summary>
public sealed class BrandingImageService(
    ITenantRepository tenants,
    IUserRepository users,
    IPrivateBlobStorageService storage,
    IUnitOfWork unitOfWork,
    ILogger<BrandingImageService> logger,
    IPublicBlobStorageService? publicStorage = null) : IBrandingImageService
{
    public async Task<Result<string>> SetTenantLogoAsync(Guid tenantId, byte[] bytes, CancellationToken cancellationToken)
    {
        var (format, error) = Validate(bytes);
        if (error is not null) return Result<string>.Failure(error);
        var tenant = await tenants.GetByIdAsync(tenantId, cancellationToken);
        if (tenant is null) return Result<string>.Failure(BrandingImageErrors.NotFound);
        // 2026-12-07: no GPS position, camera or owner details in a picture anyone with its link can open.
        bytes = ImageMetadata.Strip(bytes, format!.ContentType);
        var imageId = Guid.CreateVersion7();
        var stored = Public
            ? await UploadPublicAsync(BrandingImages.PublicTenantLogoPath(tenantId, imageId, format!), bytes, format!, cancellationToken)
            : await UploadAsync(BrandingImages.TenantLogoPath(tenantId, imageId, format!), bytes, format!, cancellationToken);
        var previous = tenant.LogoBlobName;
        tenant.LogoBlobContainer = stored.BlobContainer;
        tenant.LogoBlobName = stored.BlobName;
        tenant.UpdatedAt = DateTime.UtcNow;
        tenants.Update(tenant);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        // Emails already sent point at the previous public logo, so it stays.
        if (!BrandingImages.IsPublic(previous)) await DeleteQuietlyAsync(previous, cancellationToken);
        return Result<string>.Success(BrandingImages.TenantLogoUrl(tenantId, stored.BlobName)!);
    }

    public async Task<Result> RemoveTenantLogoAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var tenant = await tenants.GetByIdAsync(tenantId, cancellationToken);
        if (tenant is null) return Result.Failure(BrandingImageErrors.NotFound);
        var previous = tenant.LogoBlobName;
        tenant.LogoBlobContainer = null;
        tenant.LogoBlobName = null;
        tenant.UpdatedAt = DateTime.UtcNow;
        tenants.Update(tenant);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await DeleteQuietlyAsync(previous, cancellationToken);
        return Result.Success();
    }

    public async Task<Result<BrandingImageContent>> OpenTenantLogoAsync(Guid tenantId, string? version,
        CancellationToken cancellationToken)
    {
        var tenant = await tenants.GetByIdAsync(tenantId, cancellationToken);
        return await OpenAsync(tenant?.LogoBlobContainer, tenant?.LogoBlobName, version, cancellationToken);
    }

    public async Task<Result<string>> SetUserAvatarAsync(Guid userId, byte[] bytes, CancellationToken cancellationToken)
    {
        var (format, error) = Validate(bytes);
        if (error is not null) return Result<string>.Failure(error);
        var user = await users.GetByIdAsync(userId, cancellationToken);
        if (user is null) return Result<string>.Failure(BrandingImageErrors.NotFound);
        // 2026-12-07: no GPS position, camera or owner details in a picture anyone with its link can open.
        bytes = ImageMetadata.Strip(bytes, format!.ContentType);
        var imageId = Guid.CreateVersion7();
        var stored = Public
            ? await UploadPublicAsync(BrandingImages.PublicUserAvatarPath(userId, imageId, format!), bytes, format!, cancellationToken)
            : await UploadAsync(BrandingImages.UserAvatarPath(userId, imageId, format!), bytes, format!, cancellationToken);
        var previous = user.AvatarBlobName;
        user.AvatarBlobContainer = stored.BlobContainer;
        user.AvatarBlobName = stored.BlobName;
        user.UpdatedAt = DateTime.UtcNow;
        users.Update(user);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await DeleteQuietlyAsync(previous, cancellationToken);
        return Result<string>.Success(BrandingImages.UserAvatarUrl(userId, stored.BlobName)!);
    }

    public async Task<Result> RemoveUserAvatarAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(userId, cancellationToken);
        if (user is null) return Result.Failure(BrandingImageErrors.NotFound);
        var previous = user.AvatarBlobName;
        user.AvatarBlobContainer = null;
        user.AvatarBlobName = null;
        user.UpdatedAt = DateTime.UtcNow;
        users.Update(user);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await DeleteQuietlyAsync(previous, cancellationToken);
        return Result.Success();
    }

    public async Task<Result<BrandingImageContent>> OpenUserAvatarAsync(Guid userId, string? version,
        CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(userId, cancellationToken);
        return await OpenAsync(user?.AvatarBlobContainer, user?.AvatarBlobName, version, cancellationToken);
    }

    // The URL must name the current image: old or guessed versions are not served. Public images are read from their
    // own address, never through the API.
    private async Task<Result<BrandingImageContent>> OpenAsync(string? container, string? blobName, string? version,
        CancellationToken cancellationToken)
    {
        var current = BrandingImages.Version(blobName);
        if (container is null || blobName is null || current is null || BrandingImages.IsPublic(blobName) ||
            !string.Equals(current, version, StringComparison.Ordinal))
            return Result<BrandingImageContent>.Failure(BrandingImageErrors.NotFound);
        var stream = await storage.DownloadAsync(container, blobName, cancellationToken);
        return Result<BrandingImageContent>.Success(new(stream, BrandingImages.ContentTypeOf(blobName), current));
    }

    internal static (BrandingImageFormat? Format, AppError? Error) Validate(byte[] bytes)
    {
        if (bytes.Length == 0) return (null, BrandingImageErrors.Empty);
        if (bytes.Length > BrandingImages.MaxBytes) return (null, BrandingImageErrors.TooLarge);
        return BrandingImages.Detect(bytes) is { } format ? (format, null) : (null, BrandingImageErrors.UnsupportedFormat);
    }

    private async Task<Lumora.Core.Application.Features.Agents.Contracts.BlobUploadResult> UploadAsync(string blobName,
        byte[] bytes, BrandingImageFormat format, CancellationToken cancellationToken)
    {
        await using var content = new MemoryStream(bytes, writable: false);
        return await storage.UploadAsync(content, blobName, format.ContentType, cancellationToken);
    }

    private bool Public => publicStorage?.IsConfigured == true && BrandingImages.PublicBaseUrl is not null;

    private async Task<Lumora.Core.Application.Features.Agents.Contracts.BlobUploadResult> UploadPublicAsync(string blobName,
        byte[] bytes, BrandingImageFormat format, CancellationToken cancellationToken)
    {
        await publicStorage!.UploadAsync(blobName, bytes, format.ContentType, cancellationToken);
        return new(BlobContainerNames.Public, blobName, bytes.LongLength, null);
    }

    private async Task DeleteQuietlyAsync(string? blobName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(blobName)) return;
        try
        {
            if (!BrandingImages.IsPublic(blobName)) await storage.DeleteIfExistsAsync(blobName, cancellationToken);
            else if (publicStorage is not null) await publicStorage.DeleteIfExistsAsync(blobName, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The record already points at the new image; a leftover blob is harmless and never served.
            logger.LogWarning("Operation {Operation} failed. ErrorType={ErrorType}", "DeleteBrandingImage", exception.GetType().Name);
        }
    }
}
