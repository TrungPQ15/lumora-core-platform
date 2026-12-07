using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class BillingPromotionRedemptionConfiguration : IEntityTypeConfiguration<BillingPromotionRedemptionEntity>
{
    public void Configure(EntityTypeBuilder<BillingPromotionRedemptionEntity> builder)
    {
        builder.ToTable(BillingTableNames.BillingPromotionRedemptions);
        builder.HasKey(value => value.Id);
        builder.Property(value => value.Id).ValueGeneratedNever();
        builder.Property(value => value.CheckoutSessionId).HasMaxLength(255).IsRequired();
        builder.HasIndex(value => value.CheckoutSessionId).IsUnique();
        builder.Property(value => value.Plan).HasConversion<string>().HasMaxLength(20);
        builder.Property(value => value.RegularAmount).HasPrecision(10, 2);
        builder.Property(value => value.DiscountedAmount).HasPrecision(10, 2);
        builder.HasIndex(value => new { value.PromotionId, value.Status });
        builder.HasIndex(value => new { value.UserId, value.Status });
        // An account redeems each promotion at most once.
        builder.HasIndex(value => new { value.PromotionId, value.UserId }).IsUnique()
            .HasFilter($"\"Status\" = {(int)BillingRedemptionStatus.Redeemed}");
        builder.HasOne(value => value.Promotion).WithMany().HasForeignKey(value => value.PromotionId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(value => value.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(value => value.TenantId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
