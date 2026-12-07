using Lumora.Core.Application.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Features.Billing;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class BillingSettingsConfiguration : IEntityTypeConfiguration<BillingSettingsEntity>
{
    public void Configure(EntityTypeBuilder<BillingSettingsEntity> builder)
    {
        builder.ToTable(BillingTableNames.BillingSettings, table =>
        {
            table.HasCheckConstraint("CK_BillingSettings_Singleton", "\"Id\" = 1");
            BillingCatalogColumns.AddChecks(table, "BillingSettings");
        });
        builder.HasKey(value => value.Id);
        builder.Property(value => value.Id).ValueGeneratedNever();
        BillingCatalogColumns.Configure(builder);
        builder.HasData(new BillingSettingsEntity
        {
            OneMonthPrice = SubscriptionPlans.OneMonthPrice,
            SixMonthsPrice = SubscriptionPlans.SixMonthsPrice,
            OneYearPrice = SubscriptionPlans.OneYearPrice,
            TrialEnabled = false,
            TrialDays = BillingPricingRules.DefaultTrialDays,
            UpdatedAt = new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero)
        });
    }
}

/// <summary>A tenant's own billing settings: one row per tenant at most, removed with the tenant.</summary>
public sealed class TenantBillingSettingsConfiguration : IEntityTypeConfiguration<TenantBillingSettingsEntity>
{
    public void Configure(EntityTypeBuilder<TenantBillingSettingsEntity> builder)
    {
        builder.ToTable(BillingTableNames.TenantBillingSettings,
            table => BillingCatalogColumns.AddChecks(table, "TenantBillingSettings"));
        builder.HasKey(value => value.TenantId);
        builder.Property(value => value.TenantId).ValueGeneratedNever();
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(value => value.TenantId).OnDelete(DeleteBehavior.Cascade);
        BillingCatalogColumns.Configure(builder);
    }
}

/// <summary>Columns and checks shared by the platform's and the tenants' billing settings.</summary>
internal static class BillingCatalogColumns
{
    private const string Price = "BETWEEN 5 AND 10000";

    public static void AddChecks<T>(TableBuilder<T> table, string name) where T : BillingCatalogSettings
    {
        table.HasCheckConstraint($"CK_{name}_OneMonthPrice", $"\"OneMonthPrice\" {Price}");
        table.HasCheckConstraint($"CK_{name}_SixMonthsPrice", $"\"SixMonthsPrice\" {Price}");
        table.HasCheckConstraint($"CK_{name}_OneYearPrice", $"\"OneYearPrice\" {Price}");
        table.HasCheckConstraint($"CK_{name}_TrialDays", "\"TrialDays\" BETWEEN 1 AND 90");
        table.HasCheckConstraint($"CK_{name}_Version", "\"Version\" > 0");
        table.HasCheckConstraint($"CK_{name}_VndPerUsd", "\"VndPerUsd\" BETWEEN 1000 AND 100000");
        table.HasCheckConstraint($"CK_{name}_TierPrices",
            $"\"ProMonthlyPrice\" {Price} AND \"MaxMonthlyPrice\" {Price} AND \"UltraMonthlyPrice\" {Price}");
        table.HasCheckConstraint($"CK_{name}_PeriodDiscounts",
            "\"SixMonthsDiscountPercent\" BETWEEN 0 AND 50 AND \"OneYearDiscountPercent\" BETWEEN 0 AND 50");
        table.HasCheckConstraint($"CK_{name}_Session", "\"SessionWindowHours\" BETWEEN 1 AND 24");
        table.HasCheckConstraint($"CK_{name}_Budgets",
            "\"ProSessionBudgetUsd\" > 0 AND \"ProWeeklyBudgetUsd\" >= \"ProSessionBudgetUsd\"");
        table.HasCheckConstraint($"CK_{name}_Multipliers", string.Join(" AND ",
            new[] { "Free", "Max", "Ultra" }.SelectMany(tier => new[] { "Session", "Weekly" }
                .Select(window => $"\"{tier}{window}Multiplier\" BETWEEN 0.01 AND 100"))));
        table.HasCheckConstraint($"CK_{name}_TransferVat", "\"TransferVatPercent\" BETWEEN 0 AND 30");
    }

    public static void Configure<T>(EntityTypeBuilder<T> builder) where T : BillingCatalogSettings
    {
        builder.Ignore(value => value.OwnerTenantId);
        builder.Property(value => value.OneMonthPrice).HasPrecision(10, 2);
        builder.Property(value => value.SixMonthsPrice).HasPrecision(10, 2);
        builder.Property(value => value.OneYearPrice).HasPrecision(10, 2);
        builder.Property(value => value.VndPerUsd).HasPrecision(10, 2)
            .HasDefaultValue(BillingPricingRules.DefaultVndPerUsd);
        builder.Property(value => value.ProMonthlyPrice).HasPrecision(10, 2);
        builder.Property(value => value.MaxMonthlyPrice).HasPrecision(10, 2);
        builder.Property(value => value.UltraMonthlyPrice).HasPrecision(10, 2);
        builder.Property(value => value.ProSessionBudgetUsd).HasPrecision(12, 4);
        builder.Property(value => value.ProWeeklyBudgetUsd).HasPrecision(12, 4);
        builder.Property(value => value.TransferVatPercent).HasPrecision(5, 2);
        foreach (var multiplier in new[]
                 {
                     nameof(BillingCatalogSettings.FreeSessionMultiplier), nameof(BillingCatalogSettings.FreeWeeklyMultiplier),
                     nameof(BillingCatalogSettings.MaxSessionMultiplier), nameof(BillingCatalogSettings.MaxWeeklyMultiplier),
                     nameof(BillingCatalogSettings.UltraSessionMultiplier), nameof(BillingCatalogSettings.UltraWeeklyMultiplier)
                 })
        {
            builder.Property<decimal>(multiplier).HasPrecision(6, 2);
        }
        builder.Property(value => value.Version).IsConcurrencyToken();
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(value => value.UpdatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
