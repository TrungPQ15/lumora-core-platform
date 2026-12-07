using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class BankTransferReceiptConfiguration : IEntityTypeConfiguration<BankTransferReceiptEntity>
{
    public const int MaxContentLength = 500;

    public void Configure(EntityTypeBuilder<BankTransferReceiptEntity> builder)
    {
        builder.ToTable(BillingTableNames.BankTransferReceipts);
        builder.HasKey(receipt => receipt.Id);
        builder.Property(receipt => receipt.Id).ValueGeneratedNever();
        builder.Property(receipt => receipt.Provider).HasMaxLength(20).IsRequired();
        builder.Property(receipt => receipt.ProviderTransactionId).HasMaxLength(64).IsRequired();
        builder.HasIndex(receipt => new { receipt.Provider, receipt.ProviderTransactionId }).IsUnique();
        builder.Property(receipt => receipt.Gateway).HasMaxLength(100).IsRequired();
        builder.Property(receipt => receipt.AccountNumber).HasMaxLength(50).IsRequired();
        builder.Property(receipt => receipt.TransferType).HasMaxLength(10).IsRequired();
        builder.Property(receipt => receipt.Amount).HasPrecision(14, 2);
        builder.Property(receipt => receipt.PaymentCode).HasMaxLength(20);
        builder.Property(receipt => receipt.Content).HasMaxLength(MaxContentLength).IsRequired();
        builder.Property(receipt => receipt.ReferenceCode).HasMaxLength(100);
        builder.Property(receipt => receipt.TransactionDate).HasMaxLength(30);
        builder.Property(receipt => receipt.Outcome).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.HasIndex(receipt => receipt.ReceivedAt);
        builder.HasOne<PaymentEntity>().WithMany().HasForeignKey(receipt => receipt.PaymentId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
