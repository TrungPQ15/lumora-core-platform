using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class TenantAgentCategoryConfiguration : IEntityTypeConfiguration<TenantAgentCategoryEntity>
{
    public void Configure(EntityTypeBuilder<TenantAgentCategoryEntity> builder)
    {
        builder.ToTable(AgentTableNames.TenantAgentCategories);
        builder.HasKey(category => category.Id);
        builder.Property(category => category.Id).ValueGeneratedNever();
        builder.Property(category => category.Name).HasMaxLength(TenantAgentCategoryDefaults.MaxNameLength).IsRequired();
        builder.HasIndex(category => new { category.TenantId, category.SortOrder });
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(category => category.TenantId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class TenantAgentPolicyConfiguration : IEntityTypeConfiguration<TenantAgentPolicyEntity>
{
    public void Configure(EntityTypeBuilder<TenantAgentPolicyEntity> builder)
    {
        builder.ToTable(AgentTableNames.TenantAgentPolicies);
        builder.HasKey(policy => policy.TenantId);
        builder.Property(policy => policy.AllowedFunctionApiNames);
        // 0 is a real choice (no personal plugins), so only a value never set takes the database default.
        builder.Property(policy => policy.PersonalPluginLimit).HasDefaultValue(AgentConnectorLimits.DefaultPersonalOn).HasSentinel(-1);
        builder.HasOne<TenantEntity>().WithOne().HasForeignKey<TenantAgentPolicyEntity>(policy => policy.TenantId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
