using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Infrastructure.Configurations;

public class PaymentConfiguration : IEntityTypeConfiguration<PaymentEntity>
{
    public void Configure(EntityTypeBuilder<PaymentEntity> builder)
    {
        builder.ToTable(BillingTableNames.Payments);
        builder.HasKey(payment => payment.Id);
        builder.Property(payment => payment.Id).ValueGeneratedNever();

        builder.Property(payment => payment.UserId)
          .IsRequired();
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(payment => payment.TenantId)
          .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(payment => new { payment.TenantId, payment.CreatedAt });

        builder.Property(payment => payment.Plan)
          .HasConversion<string>()
          .IsRequired();

        builder.Property(payment => payment.Amount)
          .HasPrecision(12, 2)
          .IsRequired();

        builder.Property(payment => payment.Currency)
          .HasMaxLength(3)
          .IsRequired();

        builder.Property(payment => payment.Status)
          .HasConversion<string>()
          .IsRequired();

        builder.Property(payment => payment.CreatedAt)
          .IsRequired();

        builder.Property(payment => payment.FailureReason)
          .HasMaxLength(500);

        builder.HasOne(payment => payment.User)
          .WithMany(user => user.Payments)
          .HasForeignKey(payment => payment.UserId)
          .OnDelete(DeleteBehavior.Cascade);

        builder.Property(payment => payment.Version)
          .IsRequired()
          .IsConcurrencyToken();

        builder.Property(payment => payment.IdempotencyKey)
          .HasMaxLength(100)
          .IsRequired();

        builder.Property(payment => payment.RequestHash)
          .HasMaxLength(64)
          .IsRequired();

        builder.HasIndex(payment => new
        {
            payment.TenantId,
            payment.UserId,
            payment.IdempotencyKey
        }).IsUnique();

        builder.Property(payment => payment.Method)
          .HasConversion<string>()
          .HasMaxLength(20)
          .HasDefaultValue(PaymentMethod.Simulated)
          .IsRequired();
        builder.Property(payment => payment.Tier).HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(payment => payment.Note).HasMaxLength(500);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(payment => payment.RecordedByUserId)
          .OnDelete(DeleteBehavior.SetNull);
        builder.Property(payment => payment.PaymentCode).HasMaxLength(20);
        builder.HasIndex(payment => payment.PaymentCode).IsUnique();
        builder.Property(payment => payment.ProviderTransactionId).HasMaxLength(64);
        builder.HasIndex(payment => new { payment.UserId, payment.Method, payment.Status });
    }
}
