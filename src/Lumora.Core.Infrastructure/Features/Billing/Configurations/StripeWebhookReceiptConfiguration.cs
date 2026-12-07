using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class StripeWebhookReceiptConfiguration : IEntityTypeConfiguration<StripeWebhookReceiptEntity>
{
    public void Configure(EntityTypeBuilder<StripeWebhookReceiptEntity> builder)
    {
        builder.ToTable(BillingTableNames.StripeWebhookReceipts);
        builder.HasKey(receipt => receipt.EventId);
        builder.Property(receipt => receipt.EventId).HasMaxLength(100);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(receipt => receipt.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
