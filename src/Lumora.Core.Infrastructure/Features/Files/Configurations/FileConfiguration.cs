using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class FileConfiguration : IEntityTypeConfiguration<FileEntity>
{
    public const int NameMaxLength = 300;

    public void Configure(EntityTypeBuilder<FileEntity> builder)
    {
        builder.ToTable(FileTableNames.Files);
        builder.HasKey(file => file.Id);
        builder.Property(file => file.Id).ValueGeneratedNever();
        builder.HasAlternateKey(file => new { file.TenantId, file.Id });
        builder.Property(file => file.Purpose).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(file => file.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(file => file.Name).HasMaxLength(NameMaxLength).IsRequired();
        builder.Property(file => file.ContentType).HasMaxLength(200).IsRequired();
        builder.Property(file => file.ContentSha256).HasMaxLength(64);
        builder.Property(file => file.BlobContainer).HasMaxLength(63).IsRequired();
        builder.Property(file => file.BlobName).HasMaxLength(1024).IsRequired();
        builder.Property(file => file.ETag).HasMaxLength(128);
        builder.HasIndex(file => file.BlobName).IsUnique();
        // Finding the same bytes again (staging reuse, de-duplication).
        builder.HasIndex(file => new { file.TenantId, file.ContentSha256 });
        builder.HasMany(file => file.Artifacts).WithOne()
            .HasForeignKey(artifact => new { artifact.TenantId, artifact.FileId })
            .HasPrincipalKey(file => new { file.TenantId, file.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class FileDerivedArtifactConfiguration : IEntityTypeConfiguration<FileDerivedArtifactEntity>
{
    public void Configure(EntityTypeBuilder<FileDerivedArtifactEntity> builder)
    {
        builder.ToTable(FileTableNames.FileDerivedArtifacts);
        builder.HasKey(artifact => artifact.Id);
        builder.Property(artifact => artifact.Id).ValueGeneratedNever();
        builder.Property(artifact => artifact.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(artifact => artifact.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(artifact => artifact.Name).HasMaxLength(200).IsRequired();
        builder.Property(artifact => artifact.ContentType).HasMaxLength(200).IsRequired();
        builder.Property(artifact => artifact.BlobName).HasMaxLength(1024);
        builder.Property(artifact => artifact.Error).HasMaxLength(500);
        builder.HasIndex(artifact => new { artifact.TenantId, artifact.FileId, artifact.Kind, artifact.Name }).IsUnique();
    }
}
