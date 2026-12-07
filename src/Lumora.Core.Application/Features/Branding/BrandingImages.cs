using Lumora.Core.Application.Common.Constants;

namespace Lumora.Core.Application.Features.Branding;

/// <summary>An accepted image format, identified from the file's first bytes rather than its name.</summary>
public sealed record BrandingImageFormat(string ContentType, string Extension);

public static class BrandingImages
{
    public const int MaxBytes = 1024 * 1024;

    private static readonly BrandingImageFormat Png = new("image/png", "png");
    private static readonly BrandingImageFormat Jpeg = new("image/jpeg", "jpg");
    private static readonly BrandingImageFormat Webp = new("image/webp", "webp");

    /// <summary>PNG, JPEG or WebP by signature; null for anything else.</summary>
    public static BrandingImageFormat? Detect(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 8 && bytes[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            return Png;
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return Jpeg;
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8))
            return Webp;
        return null;
    }

    public static string TenantLogoPath(Guid tenantId, Guid imageId, BrandingImageFormat format) =>
        $"{BlobPathSegments.TenantsSegment}/{tenantId:D}/{BlobPathSegments.BrandingSegment}/{BlobPathSegments.LogoSegment}/{imageId:N}.{format.Extension}";

    public static string UserAvatarPath(Guid userId, Guid imageId, BrandingImageFormat format) =>
        $"{BlobPathSegments.UsersSegment}/{userId:D}/{BlobPathSegments.AvatarSegment}/{imageId:N}.{format.Extension}";

    /// <summary>The image id in a stored blob name (its file name without extension), used as the URL version.</summary>
    public static string? Version(string? blobName) =>
        string.IsNullOrEmpty(blobName) ? null : Path.GetFileNameWithoutExtension(blobName);

    public static string ContentTypeOf(string blobName) => Path.GetExtension(blobName).ToLowerInvariant() switch
    {
        ".png" => Png.ContentType,
        ".jpg" => Jpeg.ContentType,
        ".webp" => Webp.ContentType,
        _ => "application/octet-stream"
    };

    /// <summary>API paths that serve the images; the version changes with every upload, so they can be cached.</summary>
    public static string? TenantLogoUrl(Guid tenantId, string? blobName) =>
        Version(blobName) is { } version ? $"/api/tenants/{tenantId:D}/logo?v={version}" : null;

    public static string? UserAvatarUrl(Guid userId, string? blobName) =>
        Version(blobName) is { } version ? $"/api/users/{userId:D}/avatar?v={version}" : null;
}
