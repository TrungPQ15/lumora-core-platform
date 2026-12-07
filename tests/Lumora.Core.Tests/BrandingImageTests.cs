using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Branding;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class BrandingImageTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2];
    private static readonly byte[] Webp = [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, 1];

    [Fact]
    public void Formats_are_recognised_by_content_and_paths_follow_the_blob_layout()
    {
        Assert.Equal("image/png", BrandingImages.Detect(Png)!.ContentType);
        Assert.Equal("jpg", BrandingImages.Detect(Jpeg)!.Extension);
        Assert.Equal("image/webp", BrandingImages.Detect(Webp)!.ContentType);
        Assert.Null(BrandingImages.Detect("<svg onload=alert(1)>"u8));
        Assert.Null(BrandingImages.Detect("GIF89a"u8));

        var tenantId = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var imageId = Guid.Parse("22222222-2222-4222-8222-222222222222");
        var logo = BrandingImages.TenantLogoPath(tenantId, imageId, BrandingImages.Detect(Png)!);
        Assert.Equal("tenants/11111111-1111-4111-8111-111111111111/branding/logo/22222222222242228222222222222222.png", logo);
        Assert.Equal("users/11111111-1111-4111-8111-111111111111/avatar/22222222222242228222222222222222.webp",
            BrandingImages.UserAvatarPath(tenantId, imageId, BrandingImages.Detect(Webp)!));
        Assert.Equal($"/api/tenants/{tenantId}/logo?v=22222222222242228222222222222222", BrandingImages.TenantLogoUrl(tenantId, logo));
        Assert.Null(BrandingImages.UserAvatarUrl(tenantId, null));
    }

    [Fact]
    public async Task Uploading_replaces_the_image_deletes_the_old_blob_and_serves_only_the_current_version()
    {
        using var db = InMemoryAppDb.Create();
        var user = new UserEntity { Email = "lan.tran@example.test" };
        var tenant = new TenantEntity { Name = "Bike rental", Slug = $"bike-{Guid.NewGuid():N}", AccessMode = TenantAccessMode.Private };
        db.AddRange(user, tenant);
        await db.SaveChangesAsync();
        var storage = new MemoryStorage();
        var service = new BrandingImageService(new TenantRepository(db), new UserRepository(db, []), storage, new UnitOfWork(db),
            NullLogger<BrandingImageService>.Instance);

        var first = await service.SetUserAvatarAsync(user.Id, Png, default);
        var second = await service.SetUserAvatarAsync(user.Id, Jpeg, default);
        var version = second.Value!.Split("v=")[1];

        Assert.True(first.IsSuccess && second.IsSuccess);
        Assert.StartsWith($"users/{user.Id}/avatar/", user.AvatarBlobName);
        Assert.EndsWith(".jpg", user.AvatarBlobName);
        Assert.Equal([user.AvatarBlobName], storage.Blobs.Keys);
        var served = await service.OpenUserAvatarAsync(user.Id, version, default);
        Assert.Equal("image/jpeg", served.Value!.ContentType);
        Assert.False((await service.OpenUserAvatarAsync(user.Id, first.Value!.Split("v=")[1], default)).IsSuccess);
        Assert.False((await service.OpenUserAvatarAsync(user.Id, null, default)).IsSuccess);

        Assert.Equal(BrandingImageErrors.UnsupportedFormat, (await service.SetTenantLogoAsync(tenant.Id, "<svg/>"u8.ToArray(), default)).Error);
        Assert.Equal(BrandingImageErrors.TooLarge, (await service.SetTenantLogoAsync(tenant.Id, [.. Png, .. new byte[BrandingImages.MaxBytes]], default)).Error);
        Assert.Equal(BrandingImageErrors.Empty, (await service.SetTenantLogoAsync(tenant.Id, [], default)).Error);
        var logo = await service.SetTenantLogoAsync(tenant.Id, Png, default);
        Assert.StartsWith($"tenants/{tenant.Id}/branding/logo/", tenant.LogoBlobName);
        Assert.True((await service.OpenTenantLogoAsync(tenant.Id, logo.Value!.Split("v=")[1], default)).IsSuccess);

        Assert.True((await service.RemoveTenantLogoAsync(tenant.Id, default)).IsSuccess);
        Assert.True((await service.RemoveUserAvatarAsync(user.Id, default)).IsSuccess);
        Assert.Null(tenant.LogoBlobName);
        Assert.Null(user.AvatarBlobName);
        Assert.Empty(storage.Blobs);
    }

    private sealed class MemoryStorage : IPrivateBlobStorageService
    {
        public Dictionary<string, byte[]> Blobs { get; } = [];

        public async Task<BlobUploadResult> UploadAsync(Stream content, string blobName, string contentType, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            Blobs[blobName] = buffer.ToArray();
            return new("private", blobName, buffer.Length);
        }

        public Task<Stream> DownloadAsync(string containerName, string blobName, CancellationToken cancellationToken) =>
            Task.FromResult<Stream>(new MemoryStream(Blobs[blobName]));

        public Task DeleteIfExistsAsync(string blobName, CancellationToken cancellationToken)
        {
            Blobs.Remove(blobName);
            return Task.CompletedTask;
        }

        public Task SetTagsAsync(string blobName, IReadOnlyDictionary<string, string> tags, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
