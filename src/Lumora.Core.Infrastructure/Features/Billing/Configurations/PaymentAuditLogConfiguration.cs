using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Infrastructure.Configurations;

public class PaymentAuditLogConfiguration : IEntityTypeConfiguration<PaymentAuditLogEntity>
{
    public void Configure(EntityTypeBuilder<PaymentAuditLogEntity> builder)
    {
        builder.ToTable(BillingTableNames.PaymentAuditLogs);
        builder.HasKey(log => log.Id);
        builder.Property(log => log.Id).ValueGeneratedNever();

        builder.Property(log => log.UserId).IsRequired();
        builder.Property(log => log.PaymentId).IsRequired();
        builder.Property(log => log.IdempotencyKey).HasMaxLength(100).IsRequired();
        builder.Property(log => log.Action).HasConversion<string>().IsRequired();
        builder.Property(log => log.FromStatus).HasConversion<string>();
        builder.Property(log => log.ToStatus).HasConversion<string>();
        builder.Property(log => log.Message).HasMaxLength(500);
        builder.Property(log => log.CorrelationId).HasMaxLength(100);
        builder.Property(log => log.CreatedAt).IsRequired();

        builder.HasIndex(log => new { log.UserId, log.CreatedAt });
        builder.HasIndex(log => new { log.TenantId, log.CreatedAt, log.Id });
        // An audit log: never deleted or changed, so no foreign keys (the payment, user and tenant may be deleted later).
    }
}
