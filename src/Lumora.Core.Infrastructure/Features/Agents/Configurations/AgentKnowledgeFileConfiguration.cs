using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;

namespace Lumora.Core.Infrastructure.Configurations;

public class AgentKnowledgeFileConfiguration : IEntityTypeConfiguration<AgentKnowledgeFileEntity>
{
    public void Configure(EntityTypeBuilder<AgentKnowledgeFileEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentKnowledgeFiles, table =>
            table.HasCheckConstraint(
                AgentConstraintNames.KnowledgeFileVersionPositive,
                "\"FileVersion\" > 0"));

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .ValueGeneratedNever();

        builder.Property(x => x.AgentId)
            .IsRequired();

        builder.Property(x => x.TenantId).IsRequired();

        builder.Property(x => x.FileName)
            .HasMaxLength(255)
            .IsRequired();

        builder.Property(x => x.ContentType)
            .HasMaxLength(150)
            .IsRequired();

        builder.Property(x => x.FileVersion).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.ProviderFileId).HasMaxLength(200);
        builder.Property(x => x.ErrorMessage).HasMaxLength(2000);
        builder.Property(x => x.Metadata).HasColumnType("jsonb");
        builder.Property(x => x.SizeInBytes)
            .IsRequired();

        builder.Property(x => x.UploadedAt)
            .IsRequired();

        builder.HasIndex(x => new { x.TenantId, x.AgentId });
        builder.HasIndex(x => new { x.TenantId, x.Status });
        builder.HasIndex(x => new { x.TenantId, x.AgentId, x.Status });
        builder.HasIndex(x => x.AgentId);
        // Files are marked deleted, never removed, while a record points at them; storage facts live only there.
        builder.HasOne(x => x.File).WithMany().HasForeignKey(x => new { x.TenantId, x.FileId })
            .HasPrincipalKey(file => new { file.TenantId, file.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasAlternateKey(x => new { x.TenantId, x.AgentId, x.Id });

        builder.HasOne(x => x.UploadedByUser)
            .WithMany()
            .HasForeignKey(x => x.UploadedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(x => x.Agent)
            .WithMany(x => x.KnowledgeFiles)
            .HasForeignKey(x => new { x.TenantId, x.AgentId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}