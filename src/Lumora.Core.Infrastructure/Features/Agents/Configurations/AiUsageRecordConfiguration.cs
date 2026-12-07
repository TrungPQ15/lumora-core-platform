using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AiUsageRecordConfiguration : IEntityTypeConfiguration<AiUsageRecordEntity>
{
    public void Configure(EntityTypeBuilder<AiUsageRecordEntity> builder)
    {
        builder.ToTable(AgentTableNames.AiUsageRecords, table => table.HasCheckConstraint(
            AgentConstraintNames.UsageRecordSingleSource,
            "(\"MessageId\" IS NOT NULL AND \"SessionId\" IS NOT NULL AND \"GroupMessageId\" IS NULL AND \"GroupRunId\" IS NULL AND \"EvaluationRunId\" IS NULL AND \"FeatureKey\" IS NULL) OR " +
            "(\"MessageId\" IS NULL AND \"SessionId\" IS NULL AND (\"GroupMessageId\" IS NOT NULL OR \"GroupRunId\" IS NOT NULL) AND \"EvaluationRunId\" IS NULL AND \"FeatureKey\" IS NULL) OR " +
            "(\"MessageId\" IS NULL AND \"SessionId\" IS NULL AND \"GroupMessageId\" IS NULL AND \"GroupRunId\" IS NULL AND \"EvaluationRunId\" IS NOT NULL AND \"FeatureKey\" IS NULL) OR " +
            "(\"MessageId\" IS NULL AND \"SessionId\" IS NULL AND \"GroupMessageId\" IS NULL AND \"GroupRunId\" IS NULL AND \"EvaluationRunId\" IS NULL AND \"FeatureKey\" IS NOT NULL AND \"FeatureReferenceId\" IS NOT NULL)"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Provider).HasMaxLength(64).IsRequired();
        builder.Property(x => x.Metadata).HasColumnType("jsonb");
        builder.Property(x => x.CostStatus).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.EstimatedCostUsd).HasPrecision(24, 12);
        builder.Property(x => x.PricingVersion).HasMaxLength(100);
        builder.Property(x => x.InputUsdPerMillionTokens).HasPrecision(18, 8);
        builder.Property(x => x.OutputUsdPerMillionTokens).HasPrecision(18, 8);
        builder.Property(x => x.CachedInputUsdPerMillionTokens).HasPrecision(18, 8);
        builder.Property(x => x.CacheWriteUsdPerMillionTokens).HasPrecision(18, 8);
        builder.Property(x => x.AudioInputUsdPerMillionTokens).HasPrecision(18, 8);
        builder.Property(x => x.AudioOutputUsdPerMillionTokens).HasPrecision(18, 8);
        builder.Property(x => x.FeatureKey).HasMaxLength(64);
        builder.HasIndex(x => new { x.TenantId, x.FeatureKey, x.FeatureReferenceId });
        builder.HasIndex(x => new { x.TenantId, x.UserId, x.CreatedAt });
        // Plan usage limits sum an account's cost across tenants.
        builder.HasIndex(x => new { x.UserId, x.CreatedAt });
        builder.HasIndex(x => new { x.TenantId, x.AgentId, x.CreatedAt });
        builder.HasIndex(x => new { x.TenantId, x.MessageId }).IsUnique();
        builder.HasOne(x => x.Message).WithMany()
            .HasForeignKey(x => new { x.TenantId, x.SessionId, x.MessageId })
            .HasPrincipalKey(x => new { x.TenantId, x.SessionId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.TenantId, x.GroupMessageId }).IsUnique();
        builder.HasOne<AgentGroupMessageEntity>().WithMany()
            .HasForeignKey(x => new { x.TenantId, x.GroupMessageId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.TenantId, x.GroupRunId });
        builder.HasIndex(x => new { x.TenantId, x.EvaluationRunId });
        builder.HasOne<AgentGroupRunEntity>().WithMany()
            .HasForeignKey(x => new { x.TenantId, x.GroupRunId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AiModelDeploymentEntity>().WithMany()
            .HasForeignKey(x => x.AiModelDeploymentId).OnDelete(DeleteBehavior.Cascade);
    }
}
