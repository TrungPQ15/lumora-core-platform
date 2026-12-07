using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class OntologyAutomationRunConfiguration : IEntityTypeConfiguration<OntologyAutomationRunEntity>
{
    public void Configure(EntityTypeBuilder<OntologyAutomationRunEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologyAutomationRuns);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.AutomationApiName).HasMaxLength(100).IsRequired();
        builder.Property(item => item.TriggerKind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(item => item.EffectKind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(item => item.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(item => item.ObjectType).HasMaxLength(100);
        builder.Property(item => item.ObjectKey).HasMaxLength(300);
        builder.Property(item => item.LeaseOwner).HasMaxLength(100);
        builder.Property(item => item.ErrorCode).HasMaxLength(64);
        builder.Property(item => item.ErrorMessage).HasMaxLength(1000);
        // The worker's claim query, a pack's run log, and one run per scheduled time.
        builder.HasIndex(item => new { item.Status, item.NextAttemptAt });
        builder.HasIndex(item => new { item.TenantId, item.PackId, item.CreatedAt });
        builder.HasIndex(item => new { item.PackId, item.AutomationApiName, item.ScheduledFor }).IsUnique()
            .HasFilter("\"ScheduledFor\" IS NOT NULL");
        builder.HasOne<OntologyPackEntity>().WithMany()
            .HasForeignKey(item => new { item.TenantId, item.PackId })
            .HasPrincipalKey(pack => new { pack.TenantId, pack.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class OntologyOutboundHostConfiguration : IEntityTypeConfiguration<OntologyOutboundHostEntity>
{
    public void Configure(EntityTypeBuilder<OntologyOutboundHostEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologyOutboundHosts);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Host).HasMaxLength(253).IsRequired();
        builder.HasIndex(item => new { item.TenantId, item.Host }).IsUnique();
    }
}

public sealed class OntologyWebhookConfiguration : IEntityTypeConfiguration<OntologyWebhookEntity>
{
    public void Configure(EntityTypeBuilder<OntologyWebhookEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologyWebhooks);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Name).HasMaxLength(100).IsRequired();
        builder.Property(item => item.Url).HasMaxLength(2000).IsRequired();
        builder.Property(item => item.Description).HasMaxLength(500);
        builder.Property(item => item.ProtectedSecret).HasMaxLength(2000).IsRequired();
        builder.HasIndex(item => new { item.TenantId, item.Name }).IsUnique();
    }
}

public sealed class OntologyConnectorConfiguration : IEntityTypeConfiguration<OntologyConnectorEntity>
{
    public void Configure(EntityTypeBuilder<OntologyConnectorEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologyConnectors);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Name).HasMaxLength(100).IsRequired();
        builder.Property(item => item.BaseUrl).HasMaxLength(2000).IsRequired();
        builder.Property(item => item.Description).HasMaxLength(500);
        builder.Property(item => item.CredentialHeader).HasMaxLength(100);
        builder.Property(item => item.CredentialReference).HasMaxLength(200);
        builder.HasIndex(item => new { item.TenantId, item.Name }).IsUnique();
    }
}

public sealed class OntologyConnectorSyncConfiguration : IEntityTypeConfiguration<OntologyConnectorSyncEntity>
{
    public void Configure(EntityTypeBuilder<OntologyConnectorSyncEntity> builder)
    {
        builder.ToTable(OntologyTableNames.OntologyConnectorSyncs);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.ObjectType).HasMaxLength(100).IsRequired();
        builder.Property(item => item.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(item => item.ErrorMessage).HasMaxLength(1000);
        builder.HasIndex(item => new { item.TenantId, item.PackId, item.ObjectType }).IsUnique();
        builder.HasIndex(item => new { item.Status, item.UpdatedAt });
        builder.HasOne<OntologyPackEntity>().WithMany()
            .HasForeignKey(item => new { item.TenantId, item.PackId })
            .HasPrincipalKey(pack => new { pack.TenantId, pack.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
