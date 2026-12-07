using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentProviderBindingConfiguration : IEntityTypeConfiguration<AgentProviderBindingEntity>
{
    public void Configure(EntityTypeBuilder<AgentProviderBindingEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentProviderBindings, table => table.HasCheckConstraint(
            "CK_AgentProviderBindings_VoicePrices",
            "(\"VoiceTextInputUsdPerMillionTokens\" IS NULL OR \"VoiceTextInputUsdPerMillionTokens\" >= 0) AND " +
            "(\"VoiceCachedInputUsdPerMillionTokens\" IS NULL OR \"VoiceCachedInputUsdPerMillionTokens\" >= 0) AND " +
            "(\"VoiceTextOutputUsdPerMillionTokens\" IS NULL OR \"VoiceTextOutputUsdPerMillionTokens\" >= 0) AND " +
            "(\"VoiceAudioInputUsdPerMillionTokens\" IS NULL OR \"VoiceAudioInputUsdPerMillionTokens\" >= 0) AND " +
            "(\"VoiceAudioOutputUsdPerMillionTokens\" IS NULL OR \"VoiceAudioOutputUsdPerMillionTokens\" >= 0)"));
        foreach (var price in new[]
                 {
                     nameof(AgentProviderBindingEntity.VoiceTextInputUsdPerMillionTokens),
                     nameof(AgentProviderBindingEntity.VoiceCachedInputUsdPerMillionTokens),
                     nameof(AgentProviderBindingEntity.VoiceTextOutputUsdPerMillionTokens),
                     nameof(AgentProviderBindingEntity.VoiceAudioInputUsdPerMillionTokens),
                     nameof(AgentProviderBindingEntity.VoiceAudioOutputUsdPerMillionTokens)
                 })
            builder.Property<decimal?>(price).HasPrecision(18, 8);
        builder.HasKey(binding => binding.Id);
        builder.Property(binding => binding.Id).ValueGeneratedNever();
        builder.Property(binding => binding.TenantId).IsRequired();
        builder.Property(binding => binding.AgentId).IsRequired();
        builder.Property(binding => binding.Provider).HasMaxLength(100).IsRequired();
        builder.Property(binding => binding.ProviderAgentId).HasMaxLength(200);
        builder.Property(binding => binding.ProviderAgentName).HasMaxLength(200);
        builder.Property(binding => binding.ProviderAgentVersion).HasMaxLength(64);
        builder.Property(binding => binding.ProviderProjectId).HasMaxLength(200);
        builder.Property(binding => binding.ProviderProjectName).HasMaxLength(200);
        builder.Property(binding => binding.ProviderEndpoint).HasMaxLength(2048);
        builder.Property(binding => binding.ProviderVectorStoreId).HasMaxLength(200);
        builder.Property(binding => binding.ModelDeploymentName).HasMaxLength(200).IsRequired();
        builder.Property(binding => binding.RuntimeType)
            .HasConversion<string>()
            .HasMaxLength(32)
            .HasDefaultValue(AgentRuntimeType.Prompt)
            .IsRequired();
        builder.Property(binding => binding.InteractionMode)
            .HasConversion<string>()
            .HasMaxLength(32)
            .HasDefaultValue(AgentInteractionMode.Text)
            .IsRequired();
        builder.Property(binding => binding.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(binding => binding.IsActive).IsRequired();
        builder.Property(binding => binding.Metadata).HasColumnType("jsonb");
        builder.Property(binding => binding.CreatedAt).IsRequired();
        builder.Property(binding => binding.UpdatedAt).IsRequired();

        builder.HasIndex(binding => new { binding.TenantId, binding.AgentId });
        builder.HasIndex(binding => new { binding.TenantId, binding.Provider, binding.ProviderAgentId });
        builder.HasIndex(binding => new
        {
            binding.TenantId,
            binding.AgentId,
            binding.Provider,
            binding.IsActive
        });
        builder.HasIndex(binding => new
        {
            binding.TenantId,
            binding.AgentId,
            binding.Provider
        })
            .IsUnique()
            .HasFilter("\"IsActive\" = TRUE");
        builder.HasIndex(binding => binding.ProviderAgentId);
        builder.HasIndex(binding => binding.Status);
    }
}