using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

// Phase 14: one row per tenant with the retention period for archived agents' files.
public sealed class AgentRetentionSettingsConfiguration : IEntityTypeConfiguration<AgentRetentionSettingsEntity>
{
    public void Configure(EntityTypeBuilder<AgentRetentionSettingsEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentRetentionSettings);
        builder.HasKey(settings => settings.TenantId);
        builder.Property(settings => settings.TenantId).ValueGeneratedNever();
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(settings => settings.TenantId).OnDelete(DeleteBehavior.Cascade);
    }
}
