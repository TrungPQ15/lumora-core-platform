using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Constants;

namespace Lumora.Core.Infrastructure.Configurations;

public class SubscriptionConfiguration : IEntityTypeConfiguration<SubscriptionEntity>
{
    public void Configure(EntityTypeBuilder<SubscriptionEntity> builder)
    {
        builder.ToTable(BillingTableNames.Subscriptions);
        builder.HasKey(subscription => subscription.Id);
        builder.Property(subscription => subscription.Id).ValueGeneratedNever();

        builder.Property(subscription => subscription.UserId)
          .IsRequired();

        // One subscription per account in each tenant: paid access in one tenant does not count in another.
        builder.HasIndex(subscription => new { subscription.UserId, subscription.TenantId })
          .IsUnique();
        builder.HasIndex(subscription => subscription.TenantId);

        builder.Property(subscription => subscription.Plan)
          .HasConversion<string>()
          .IsRequired();

        builder.Property(subscription => subscription.CreatedAt)
          .IsRequired();

        builder.Property(subscription => subscription.UpdatedAt)
          .IsRequired();

        builder.Property(subscription => subscription.ExpiresAt)
          .IsRequired();

        builder.Property(subscription => subscription.StripeCustomerId).HasMaxLength(100);
        builder.HasIndex(subscription => subscription.StripeCustomerId).IsUnique();
        builder.Property(subscription => subscription.StripeSubscriptionId).HasMaxLength(100);
        builder.HasIndex(subscription => subscription.StripeSubscriptionId).IsUnique();
        builder.Property(subscription => subscription.BillingStatus).HasMaxLength(40);
        builder.Property(subscription => subscription.CheckoutSessionId).HasMaxLength(255);
        builder.Property(subscription => subscription.CheckoutRequestKey).HasMaxLength(100);
        builder.Property(subscription => subscription.CheckoutPlan).HasConversion<string>();
        // Rows from before tiers were Premium, which is Pro: the migration fills the new column with Pro.
        builder.Property(subscription => subscription.Tier).HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(subscription => subscription.ScheduledTier).HasConversion<string>().HasMaxLength(10);
        builder.Property(subscription => subscription.CheckoutTier).HasConversion<string>().HasMaxLength(10);
        builder.Property(subscription => subscription.AccessMethod).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(subscription => subscription.ExpiresAt);
        builder.Property(subscription => subscription.TrialUsedAt);

        builder.HasOne(subscription => subscription.User)
          .WithMany()
          .HasForeignKey(subscription => subscription.UserId)
          .OnDelete(DeleteBehavior.Cascade);
        // A tenant with paid access left cannot be deleted (data lifecycle checks it), so cascading is safe.
        builder.HasOne<TenantEntity>()
          .WithMany()
          .HasForeignKey(subscription => subscription.TenantId)
          .OnDelete(DeleteBehavior.Cascade);
    }
}
