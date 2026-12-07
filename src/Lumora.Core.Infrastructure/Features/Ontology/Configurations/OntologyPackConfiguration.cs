using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class OntologyPackConfiguration : IEntityTypeConfiguration<OntologyPackEntity>
{
    public const int ApiNameMaxLength = 100;
    public const int DisplayNameMaxLength = 200;
    public const int DescriptionMaxLength = 2000;

    public void Configure(EntityTypeBuilder<OntologyPackEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologyPacks);
        builder.HasKey(pack => pack.Id);
        builder.Property(pack => pack.Id).ValueGeneratedNever();
        builder.HasAlternateKey(pack => new { pack.TenantId, pack.Id });
        builder.Property(pack => pack.ApiName).HasMaxLength(ApiNameMaxLength).IsRequired();
        builder.Property(pack => pack.DisplayName).HasMaxLength(DisplayNameMaxLength).IsRequired();
        builder.Property(pack => pack.Description).HasMaxLength(DescriptionMaxLength);
        builder.Property(pack => pack.Visibility).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(pack => pack.Groups).HasColumnType("text[]").IsRequired();
        // API names are the pack's identity in the tenant.
        builder.HasIndex(pack => new { pack.TenantId, pack.ApiName }).IsUnique();
        // Phase 12: the uploaded model and mapping files; a file in use is never released.
        builder.HasOne<FileEntity>().WithMany().HasForeignKey(pack => new { pack.TenantId, pack.ModelFileId })
            .HasPrincipalKey(file => new { file.TenantId, file.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<FileEntity>().WithMany().HasForeignKey(pack => new { pack.TenantId, pack.MappingFileId })
            .HasPrincipalKey(file => new { file.TenantId, file.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.Property(pack => pack.ModelSummary).HasColumnType("jsonb");
        builder.Property(pack => pack.SystemKey).HasMaxLength(ApiNameMaxLength);
        builder.Property(pack => pack.SystemBase).HasColumnType("jsonb");
        builder.Property(pack => pack.SystemBaseHash).HasMaxLength(64);
    }
}

public sealed class OntologyPackVersionConfiguration : IEntityTypeConfiguration<OntologyPackVersionEntity>
{
    public const int OperationalSpecMaxLength = 50_000;
    public const int NotesMaxLength = 2000;

    public void Configure(EntityTypeBuilder<OntologyPackVersionEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologyPackVersions);
        builder.HasKey(version => version.Id);
        builder.Property(version => version.Id).ValueGeneratedNever();
        builder.HasAlternateKey(version => new { version.TenantId, version.Id });
        builder.Property(version => version.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(version => version.OperationalSpec).HasMaxLength(OperationalSpecMaxLength);
        builder.Property(version => version.Notes).HasMaxLength(NotesMaxLength);
        builder.Property(version => version.ContentHash).HasMaxLength(64);
        builder.Property(version => version.Imports).HasColumnType("text[]").IsRequired();
        builder.HasIndex(version => new { version.TenantId, version.PackId, version.Number }).IsUnique();
        // At most one editable draft per pack.
        builder.HasIndex(version => new { version.TenantId, version.PackId })
            .IsUnique()
            .HasFilter($"\"{nameof(OntologyPackVersionEntity.Status)}\" = '{nameof(OntologyPackVersionStatus.Draft)}'")
            .HasDatabaseName("IX_OntologyPackVersions_OneDraftPerPack");
        builder.HasOne(version => version.Pack)
            .WithMany(pack => pack.Versions)
            .HasForeignKey(version => new { version.TenantId, version.PackId })
            .HasPrincipalKey(pack => new { pack.TenantId, pack.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class OntologyDefinitionConfiguration : IEntityTypeConfiguration<OntologyDefinitionEntity>
{
    public const int ApiNameMaxLength = 100;

    public void Configure(EntityTypeBuilder<OntologyDefinitionEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologyDefinitions);
        builder.HasKey(definition => definition.Id);
        builder.Property(definition => definition.Id).ValueGeneratedNever();
        builder.Property(definition => definition.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(definition => definition.ApiName).HasMaxLength(ApiNameMaxLength).IsRequired();
        builder.Property(definition => definition.Body).HasColumnType("jsonb").IsRequired();
        builder.HasIndex(definition => new { definition.TenantId, definition.VersionId, definition.Kind, definition.ApiName })
            .IsUnique();
        // Discarding a draft removes its definitions; published versions are never deleted.
        builder.HasOne(definition => definition.Version)
            .WithMany(version => version.Definitions)
            .HasForeignKey(definition => new { definition.TenantId, definition.VersionId })
            .HasPrincipalKey(version => new { version.TenantId, version.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

// Phase 13 (P13-D2): one row per person an ontology is shared with.
public sealed class OntologyPackShareConfiguration : IEntityTypeConfiguration<OntologyPackShareEntity>
{
    public void Configure(EntityTypeBuilder<OntologyPackShareEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologyPackShares);
        builder.HasKey(share => share.Id);
        builder.Property(share => share.Id).ValueGeneratedNever();
        builder.HasIndex(share => new { share.TenantId, share.PackId, share.UserId }).IsUnique();
        builder.HasIndex(share => new { share.TenantId, share.UserId });
        builder.HasOne<OntologyPackEntity>().WithMany().HasForeignKey(share => new { share.TenantId, share.PackId })
            .HasPrincipalKey(pack => new { pack.TenantId, pack.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(share => share.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

// 2026-11-27: an ontology shared with a department; gone with the pack or the department.
public sealed class OntologyPackDepartmentShareConfiguration : IEntityTypeConfiguration<OntologyPackDepartmentShareEntity>
{
    public void Configure(EntityTypeBuilder<OntologyPackDepartmentShareEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologyPackDepartmentShares);
        builder.HasKey(share => share.Id);
        builder.Property(share => share.Id).ValueGeneratedNever();
        builder.HasIndex(share => new { share.TenantId, share.PackId, share.DepartmentId }).IsUnique();
        builder.HasIndex(share => new { share.TenantId, share.DepartmentId });
        builder.HasOne<OntologyPackEntity>().WithMany().HasForeignKey(share => new { share.TenantId, share.PackId })
            .HasPrincipalKey(pack => new { pack.TenantId, pack.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<DepartmentEntity>().WithMany().HasForeignKey(share => share.DepartmentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(share => share.SharedByUserId).OnDelete(DeleteBehavior.SetNull);
    }
}
