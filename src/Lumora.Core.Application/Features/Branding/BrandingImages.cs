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

    /// <summary>
    /// Every blob in the public container starts with this; the name alone tells a public image from one kept in the
    /// private container before public storage existed.
    /// </summary>
    public const string PublicPrefix = "branding/";

    /// <summary>The Lumora mark shown in emails of a workspace without a logo.</summary>
    public const string DefaultLogoPath = PublicPrefix + "default/lumora-logo.png";

    /// <summary>Where public images are read, without a trailing slash; null until public storage is configured.</summary>
    public static string? PublicBaseUrl { get; private set; }

    /// <summary>Set once at start-up from <c>Storage:PublicBaseUrl</c> (or the public container's address).</summary>
    public static void UsePublicBaseUrl(string? baseUrl) =>
        PublicBaseUrl = Uri.TryCreate(baseUrl?.Trim().TrimEnd('/'), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri.AbsoluteUri.TrimEnd('/')
            : null;

    public static bool IsPublic(string? blobName) => blobName?.StartsWith(PublicPrefix, StringComparison.Ordinal) == true;

    /// <summary>The address of a public image, or null when public storage is not configured.</summary>
    public static string? PublicUrl(string blobName) => PublicBaseUrl is { } baseUrl ? $"{baseUrl}/{blobName}" : null;

    /// <summary>The default logo's address for emails, or null when public storage is not configured.</summary>
    public static string? DefaultLogoUrl => PublicUrl(DefaultLogoPath);

    public static string PublicTenantLogoPath(Guid tenantId, Guid imageId, BrandingImageFormat format) =>
        $"{PublicPrefix}{BlobPathSegments.TenantsSegment}/{tenantId:D}/{BlobPathSegments.LogoSegment}/{imageId:N}.{format.Extension}";

    public static string PublicUserAvatarPath(Guid userId, Guid imageId, BrandingImageFormat format) =>
        $"{PublicPrefix}{BlobPathSegments.UsersSegment}/{userId:D}/{BlobPathSegments.AvatarSegment}/{imageId:N}.{format.Extension}";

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

    /// <summary>
    /// Where an image is read: a public image's absolute address, or for one stored before public storage the API path
    /// that serves it. The version changes with every upload, so both can be cached.
    /// </summary>
    public static string? TenantLogoUrl(Guid tenantId, string? blobName) =>
        IsPublic(blobName) ? PublicUrl(blobName!)
        : Version(blobName) is { } version ? $"/api/tenants/{tenantId:D}/logo?v={version}" : null;

    public static string? UserAvatarUrl(Guid userId, string? blobName) =>
        IsPublic(blobName) ? PublicUrl(blobName!)
        : Version(blobName) is { } version ? $"/api/users/{userId:D}/avatar?v={version}" : null;
}
