using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class IngestionJobConfiguration : IEntityTypeConfiguration<IngestionJobEntity>
{
    public void Configure(EntityTypeBuilder<IngestionJobEntity> builder)
    {
        builder.ToTable(AgentTableNames.IngestionJobs, table =>
            table.HasCheckConstraint(
                AgentConstraintNames.IngestionJobAttemptCountNonNegative,
                "\"AttemptCount\" >= 0"));
        builder.HasKey(job => job.Id);
        builder.Property(job => job.Id).ValueGeneratedNever();
        builder.Property(job => job.TenantId).IsRequired();
        builder.Property(job => job.AgentId).IsRequired();
        builder.Property(job => job.KnowledgeFileId).IsRequired();
        builder.Property(job => job.JobType).HasConversion<string>().HasMaxLength(64).IsRequired();
        builder.Property(job => job.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(job => job.AttemptCount).IsRequired();
        builder.Property(job => job.ErrorMessage).HasMaxLength(2000);
        builder.Property(job => job.Metadata).HasColumnType("jsonb");
        builder.Property(job => job.CreatedAt).IsRequired();

        builder.HasIndex(job => new { job.TenantId, job.AgentId });
        builder.HasIndex(job => new { job.TenantId, job.Status });
        builder.HasIndex(job => new { job.TenantId, job.AgentId, job.Status });
        builder.HasIndex(job => job.KnowledgeFileId);
        builder.HasIndex(job => job.CreatedAt);

        builder.HasOne(job => job.Tenant)
            .WithMany()
            .HasForeignKey(job => job.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(job => job.Agent)
            .WithMany(agent => agent.IngestionJobs)
            .HasForeignKey(job => new { job.TenantId, job.AgentId })
            .HasPrincipalKey(agent => new { agent.TenantId, agent.Id })
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(job => job.KnowledgeFile)
            .WithMany(file => file.IngestionJobs)
            .HasForeignKey(job => new { job.TenantId, job.AgentId, job.KnowledgeFileId })
            .HasPrincipalKey(file => new { file.TenantId, file.AgentId, file.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}