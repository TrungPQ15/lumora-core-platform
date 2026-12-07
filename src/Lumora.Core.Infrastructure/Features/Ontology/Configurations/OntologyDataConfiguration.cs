using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class OntologySourceFileConfiguration : IEntityTypeConfiguration<OntologySourceFileEntity>
{
    public void Configure(EntityTypeBuilder<OntologySourceFileEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologySourceFiles);
        builder.HasKey(file => file.Id);
        builder.Property(file => file.Id).ValueGeneratedNever();
        builder.HasAlternateKey(file => new { file.TenantId, file.Id });
        builder.Property(file => file.FileName).HasMaxLength(300).IsRequired();
        builder.Property(file => file.ContentType).HasMaxLength(120).IsRequired();
        builder.Property(file => file.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(file => file.IndexErrors).HasColumnType("jsonb");
        // A binding names its file, so a pack holds one file per name; uploading again replaces it.
        builder.HasIndex(file => new { file.TenantId, file.PackId, file.FileName }).IsUnique();
        // Storage facts live only on the file (Phase 7 contract step).
        builder.HasOne(x => x.File).WithMany().HasForeignKey(x => new { x.TenantId, x.FileId })
            .HasPrincipalKey(stored => new { stored.TenantId, stored.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(file => file.Pack).WithMany()
            .HasForeignKey(file => new { file.TenantId, file.PackId })
            .HasPrincipalKey(pack => new { pack.TenantId, pack.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class OntologyObjectConfiguration : IEntityTypeConfiguration<OntologyObjectEntity>
{
    public const int PrimaryKeyMaxLength = 200;
    public const int TitleMaxLength = 300;

    public void Configure(EntityTypeBuilder<OntologyObjectEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologyObjects);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.ObjectType).HasMaxLength(100).IsRequired();
        builder.Property(item => item.PrimaryKey).HasMaxLength(PrimaryKeyMaxLength).IsRequired();
        builder.Property(item => item.Title).HasMaxLength(TitleMaxLength);
        builder.Property(item => item.Properties).HasColumnType("jsonb").IsRequired();
        builder.Property(item => item.Version).HasDefaultValue(1).IsConcurrencyToken();
        builder.HasIndex(item => new { item.TenantId, item.PackId, item.ObjectType, item.PrimaryKey }).IsUnique();
        builder.HasIndex(item => item.SourceFileId);
        builder.HasOne<OntologyPackEntity>().WithMany()
            .HasForeignKey(item => new { item.TenantId, item.PackId })
            .HasPrincipalKey(pack => new { pack.TenantId, pack.Id })
            .OnDelete(DeleteBehavior.Cascade);
        // Deleting a source file deletes the objects it produced.
        builder.HasOne<OntologySourceFileEntity>().WithMany()
            .HasForeignKey(item => new { item.TenantId, item.SourceFileId })
            .HasPrincipalKey(file => new { file.TenantId, file.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
