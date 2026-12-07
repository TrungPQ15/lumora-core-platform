using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class OntologyActionProposalConfiguration : IEntityTypeConfiguration<OntologyActionProposalEntity>
{
    public const int SummaryMaxLength = 500;

    public void Configure(EntityTypeBuilder<OntologyActionProposalEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologyActionProposals);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.ActionType).HasMaxLength(100).IsRequired();
        builder.Property(item => item.Parameters).HasColumnType("jsonb").IsRequired();
        builder.Property(item => item.Summary).HasMaxLength(SummaryMaxLength).IsRequired();
        builder.Property(item => item.Confirmation).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(item => item.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(item => item.FailureMessage).HasMaxLength(1000);
        // Pending approvals per pack, a thread's proposals, and a run's proposals.
        builder.HasIndex(item => new { item.TenantId, item.PackId, item.Status });
        builder.HasIndex(item => new { item.TenantId, item.SessionId });
        builder.HasIndex(item => item.RunId);
        builder.HasOne<OntologyPackEntity>().WithMany()
            .HasForeignKey(item => new { item.TenantId, item.PackId })
            .HasPrincipalKey(pack => new { pack.TenantId, pack.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<OntologyPackVersionEntity>().WithMany()
            .HasForeignKey(item => new { item.TenantId, item.VersionId })
            .HasPrincipalKey(version => new { version.TenantId, version.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class OntologyActionLogEntryConfiguration : IEntityTypeConfiguration<OntologyActionLogEntryEntity>
{
    public void Configure(EntityTypeBuilder<OntologyActionLogEntryEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologyActionLog);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.ActionType).HasMaxLength(100).IsRequired();
        builder.Property(item => item.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(item => item.Parameters).HasColumnType("jsonb").IsRequired();
        builder.Property(item => item.Edits).HasColumnType("jsonb").IsRequired();
        builder.Property(item => item.Summary).HasMaxLength(OntologyActionProposalConfiguration.SummaryMaxLength).IsRequired();
        builder.Property(item => item.CorrelationId).HasMaxLength(100);
        builder.HasIndex(item => new { item.TenantId, item.PackId, item.CreatedAt, item.Id });
        // An entry is reverted at most once, even under concurrent requests.
        builder.HasIndex(item => item.RevertsLogId).IsUnique().HasFilter("\"RevertsLogId\" IS NOT NULL");
        builder.HasOne<OntologyPackEntity>().WithMany()
            .HasForeignKey(item => new { item.TenantId, item.PackId })
            .HasPrincipalKey(pack => new { pack.TenantId, pack.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<OntologyPackVersionEntity>().WithMany()
            .HasForeignKey(item => new { item.TenantId, item.VersionId })
            .HasPrincipalKey(version => new { version.TenantId, version.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<OntologyActionLogEntryEntity>().WithMany()
            .HasForeignKey(item => item.RevertsLogId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class OntologyObjectEditConfiguration : IEntityTypeConfiguration<OntologyObjectEditEntity>
{
    public void Configure(EntityTypeBuilder<OntologyObjectEditEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologyObjectEdits);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.ObjectType).HasMaxLength(100).IsRequired();
        builder.Property(item => item.PrimaryKey).HasMaxLength(OntologyObjectConfiguration.PrimaryKeyMaxLength).IsRequired();
        builder.Property(item => item.Properties).HasColumnType("jsonb").IsRequired();
        builder.HasIndex(item => new { item.TenantId, item.PackId, item.ObjectType, item.PrimaryKey }).IsUnique();
        builder.HasOne<OntologyPackEntity>().WithMany()
            .HasForeignKey(item => new { item.TenantId, item.PackId })
            .HasPrincipalKey(pack => new { pack.TenantId, pack.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
