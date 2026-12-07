using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class BillingPromotionConfiguration : IEntityTypeConfiguration<BillingPromotionEntity>
{
    public void Configure(EntityTypeBuilder<BillingPromotionEntity> builder)
    {
        builder.ToTable(BillingTableNames.BillingPromotions, table =>
        {
            table.HasCheckConstraint("CK_BillingPromotions_DiscountPercent", "\"DiscountPercent\" BETWEEN 1 AND 90");
            table.HasCheckConstraint("CK_BillingPromotions_Plans", "\"Plans\" BETWEEN 1 AND 7");
            table.HasCheckConstraint("CK_BillingPromotions_Window", "\"EndsAt\" IS NULL OR \"EndsAt\" > \"StartsAt\"");
            // Campaigns are automatic, so they must end; coupons are identified by their code.
            table.HasCheckConstraint("CK_BillingPromotions_KindShape",
                "(\"Kind\" = 0 AND \"Code\" IS NULL AND \"EndsAt\" IS NOT NULL) OR (\"Kind\" = 1 AND \"Code\" IS NOT NULL)");
            table.HasCheckConstraint("CK_BillingPromotions_MaxRedemptions",
                "\"MaxRedemptions\" IS NULL OR \"MaxRedemptions\" > 0");
            table.HasCheckConstraint("CK_BillingPromotions_Version", "\"Version\" > 0");
        });
        builder.HasKey(value => value.Id);
        builder.Property(value => value.Id).ValueGeneratedNever();
        builder.Property(value => value.Name).HasMaxLength(120).IsRequired();
        builder.Property(value => value.Code).HasMaxLength(32);
        builder.HasIndex(value => value.Code).IsUnique().HasFilter("\"Code\" IS NOT NULL");
        builder.HasIndex(value => new { value.Kind, value.IsActive, value.StartsAt });
        builder.HasIndex(value => value.TenantId);
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(value => value.TenantId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(value => value.Version).IsConcurrencyToken();
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(value => value.CreatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(value => value.UpdatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
