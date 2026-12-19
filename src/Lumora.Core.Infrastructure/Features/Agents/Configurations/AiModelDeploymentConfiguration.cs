using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AiModelDeploymentConfiguration : IEntityTypeConfiguration<AiModelDeploymentEntity>
{
    public void Configure(EntityTypeBuilder<AiModelDeploymentEntity> builder)
    {
        builder.ToTable(AgentTableNames.AiModelDeployments, table =>
        {
            table.HasCheckConstraint("CK_AiModelDeployments_InputPrice", "\"InputUsdPerMillionTokens\" >= 0");
            table.HasCheckConstraint("CK_AiModelDeployments_CachedInputPrice", "\"CachedInputUsdPerMillionTokens\" >= 0");
            table.HasCheckConstraint("CK_AiModelDeployments_CacheWritePrice", "\"CacheWriteUsdPerMillionTokens\" >= 0");
            table.HasCheckConstraint("CK_AiModelDeployments_OutputPrice", "\"OutputUsdPerMillionTokens\" >= 0");
            table.HasCheckConstraint("CK_AiModelDeployments_AudioInputPrice", "\"AudioInputUsdPerMillionTokens\" >= 0");
            table.HasCheckConstraint("CK_AiModelDeployments_AudioOutputPrice", "\"AudioOutputUsdPerMillionTokens\" >= 0");
        });
        builder.HasKey(deployment => deployment.Id);
        builder.Property(deployment => deployment.Id).ValueGeneratedNever();
        builder.Property(deployment => deployment.DisplayName).HasMaxLength(200).IsRequired();
        builder.Property(deployment => deployment.Type)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();
        builder.Property(deployment => deployment.ModelName).HasMaxLength(120).IsRequired();
        builder.Property(deployment => deployment.DeploymentName).HasMaxLength(120).IsRequired();
        builder.Property(deployment => deployment.IsDefault).IsRequired().HasDefaultValue(false);
        builder.Property(deployment => deployment.IsEnabled).IsRequired().HasDefaultValue(true);
        builder.Property(deployment => deployment.IsVisibleToAdmins).IsRequired().HasDefaultValue(true);
        builder.Property(deployment => deployment.ReasoningEffort).HasConversion<string>().HasMaxLength(16);
        builder.Property(deployment => deployment.InputUsdPerMillionTokens).HasPrecision(18, 8);
        builder.Property(deployment => deployment.CachedInputUsdPerMillionTokens).HasPrecision(18, 8);
        builder.Property(deployment => deployment.CacheWriteUsdPerMillionTokens).HasPrecision(18, 8);
        builder.Property(deployment => deployment.OutputUsdPerMillionTokens).HasPrecision(18, 8);
        builder.Property(deployment => deployment.AudioInputUsdPerMillionTokens).HasPrecision(18, 8);
        builder.Property(deployment => deployment.AudioOutputUsdPerMillionTokens).HasPrecision(18, 8);
        builder.Property(deployment => deployment.Metadata).HasColumnType("jsonb");
        builder.Property(deployment => deployment.CreatedAt).IsRequired();
        builder.Property(deployment => deployment.UpdatedAt).IsRequired();

        builder.HasIndex(deployment => deployment.DeploymentName).IsUnique();
        builder.HasIndex(deployment => deployment.Type);
        builder.HasIndex(deployment => deployment.IsEnabled);
        builder.HasIndex(deployment => deployment.IsDefault);
        builder.HasIndex(deployment => deployment.IsVisibleToAdmins);
    }
}
