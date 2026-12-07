using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLogEntity>
{
    public void Configure(EntityTypeBuilder<AuditLogEntity> builder)
    {
        builder.ToTable(AuditTableNames.AuditLogs);
        builder.HasKey(log => new { log.Id, log.CreatedAt });
        builder.Property(log => log.Id).ValueGeneratedNever();
        builder.Property(log => log.TenantId).IsRequired();
        builder.Property(log => log.Action).HasMaxLength(100).IsRequired();
        builder.Property(log => log.EntityType).HasMaxLength(100).IsRequired();
        builder.Property(log => log.Outcome).HasConversion<string>().HasMaxLength(50).IsRequired();
        builder.Property(log => log.IpAddress).HasMaxLength(64);
        builder.Property(log => log.UserAgent).HasMaxLength(512);
        builder.Property(log => log.CorrelationId).HasMaxLength(100);
        builder.Property(log => log.Metadata).HasColumnType("jsonb");
        builder.Property(log => log.CreatedAt).IsRequired();

        builder.HasIndex(log => new { log.TenantId, log.CreatedAt });
        builder.HasIndex(log => new { log.TenantId, log.EntityType, log.EntityId, log.CreatedAt });
        builder.HasIndex(log => new { log.TenantId, log.UserId, log.CreatedAt });
        builder.HasIndex(log => new { log.TenantId, log.Action, log.CreatedAt });
        builder.HasIndex(log => new { log.TenantId, log.Outcome, log.CreatedAt });
        builder.HasIndex(log => log.CorrelationId);
        builder.HasIndex(log => log.CreatedAt);

        // Audit logs are never deleted or changed (owner, 2026-11-26): no foreign keys, so deleting a user or a tenant
        // leaves every entry as it was, with the ids as plain values.
    }
}