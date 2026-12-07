using System.ComponentModel.DataAnnotations;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Branding;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Branding.Controllers;

public sealed class BrandingImageUploadRequest
{
    [Required]
    public IFormFile? File { get; init; }
}

public sealed record BrandingImageResponse(string Url);

/// <summary>
/// Tenant logos and user avatars. Images are read through the API with the version from the record's URL (an old or
/// guessed version is 404), so they can be cached and shown in plain image tags without credentials.
/// </summary>
[ApiController]
[Authorize]
public sealed class BrandingImagesController(IBrandingImageService images, ICurrentUser currentUser) : ControllerBase
{
    private const long MaxRequestBytes = BrandingImages.MaxBytes + 64 * 1024;

    [HttpPut(ApiRoutes.TenantLogo)]
    [Authorize(Policy = Permissions.Tenant.Update)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxRequestBytes)]
    [EndpointSummary("Upload a tenant's logo (PNG, JPEG or WebP, at most 1 MB)")]
    public async Task<ActionResult<BrandingImageResponse>> UploadTenantLogo(Guid tenantId,
        [FromForm] BrandingImageUploadRequest request, CancellationToken cancellationToken)
    {
        var bytes = await ReadAsync(request.File, cancellationToken);
        var result = await images.SetTenantLogoAsync(tenantId, bytes, cancellationToken);
        return result.IsSuccess ? Ok(new BrandingImageResponse(result.Value!)) : this.ToErrorResult<BrandingImageResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.TenantLogo)]
    [Authorize(Policy = Permissions.Tenant.Update)]
    [EndpointSummary("Remove a tenant's logo")]
    public async Task<IActionResult> RemoveTenantLogo(Guid tenantId, CancellationToken cancellationToken)
    {
        var result = await images.RemoveTenantLogoAsync(tenantId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpGet(ApiRoutes.TenantLogo)]
    [AllowAnonymous]
    [EndpointSummary("Read a tenant's logo at the version its URL names")]
    public Task<IActionResult> GetTenantLogo(Guid tenantId, [FromQuery(Name = "v")] string? version,
        CancellationToken cancellationToken) =>
        ServeAsync(() => images.OpenTenantLogoAsync(tenantId, version, cancellationToken), "public");

    [HttpPut(ApiRoutes.MyAvatar)]
    [Authorize(Policy = Permissions.Settings.Update)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxRequestBytes)]
    [EndpointSummary("Upload the signed-in user's profile picture (PNG, JPEG or WebP, at most 1 MB)")]
    public async Task<ActionResult<BrandingImageResponse>> UploadMyAvatar([FromForm] BrandingImageUploadRequest request,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid userId) return Unauthorized();
        var bytes = await ReadAsync(request.File, cancellationToken);
        var result = await images.SetUserAvatarAsync(userId, bytes, cancellationToken);
        return result.IsSuccess ? Ok(new BrandingImageResponse(result.Value!)) : this.ToErrorResult<BrandingImageResponse>(result.Error!);
    }

    [HttpDelete(ApiRoutes.MyAvatar)]
    [Authorize(Policy = Permissions.Settings.Update)]
    [EndpointSummary("Remove the signed-in user's profile picture")]
    public async Task<IActionResult> RemoveMyAvatar(CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid userId) return Unauthorized();
        var result = await images.RemoveUserAvatarAsync(userId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpGet(ApiRoutes.UserAvatar)]
    [AllowAnonymous]
    [EndpointSummary("Read a user's profile picture at the version its URL names")]
    public Task<IActionResult> GetUserAvatar(Guid userId, [FromQuery(Name = "v")] string? version,
        CancellationToken cancellationToken) =>
        ServeAsync(() => images.OpenUserAvatarAsync(userId, version, cancellationToken), "private");

    // Reads one byte past the limit so the service can refuse a file that is too large without buffering more.
    private static async Task<byte[]> ReadAsync(IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0) return [];
        await using var input = file.OpenReadStream();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(chunk, cancellationToken)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > BrandingImages.MaxBytes) break;
        }
        return buffer.ToArray();
    }

    private async Task<IActionResult> ServeAsync(Func<Task<Lumora.Core.Application.Common.Result<BrandingImageContent>>> open,
        string cacheScope)
    {
        var result = await open();
        if (!result.IsSuccess) return NotFound();
        // The version is part of the URL, so the bytes behind it never change.
        Response.Headers.CacheControl = $"{cacheScope}, max-age=31536000, immutable";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.Value!.Content, result.Value.ContentType, enableRangeProcessing: false,
            entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{result.Value.Version}\""), lastModified: null);
    }
}
