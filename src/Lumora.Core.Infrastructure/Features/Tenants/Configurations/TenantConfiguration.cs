using System.Text.Json;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class TenantConfiguration : IEntityTypeConfiguration<TenantEntity>
{
    public void Configure(EntityTypeBuilder<TenantEntity> builder)
    {
        builder.ToTable(TenantTableNames.Tenants);
        builder.HasKey(tenant => tenant.Id);
        builder.Property(tenant => tenant.Id).ValueGeneratedNever();
        builder.Property(tenant => tenant.Name).HasMaxLength(200).IsRequired();
        builder.Property(tenant => tenant.Slug).HasMaxLength(100).IsRequired();
        builder.Property(tenant => tenant.DisplayName).HasMaxLength(200);
        builder.Property(tenant => tenant.Description).HasMaxLength(2000);
        builder.Property(tenant => tenant.AccessMode).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(tenant => tenant.IsActive).IsRequired();
        builder.Property(tenant => tenant.LogoBlobContainer).HasMaxLength(63);
        builder.Property(tenant => tenant.LogoBlobName).HasMaxLength(1024);
        builder.Property(tenant => tenant.PreferredLanguage).HasMaxLength(10);
        builder.Property(tenant => tenant.PrimaryColor).HasMaxLength(32);
        builder.Property(tenant => tenant.Metadata)
            .HasColumnType("jsonb")
            .Metadata.SetValueComparer(new ValueComparer<JsonDocument>(
                (left, right) => left == null
                    ? right == null
                    : right != null && left.RootElement.GetRawText() == right.RootElement.GetRawText(),
                value => value.RootElement.GetRawText().GetHashCode(StringComparison.Ordinal),
                value => JsonDocument.Parse(value.RootElement.GetRawText(), new JsonDocumentOptions())));
        builder.Property(tenant => tenant.CreatedAt).IsRequired();
        builder.Property(tenant => tenant.UpdatedAt).IsRequired();
        builder.HasIndex(tenant => tenant.Slug).IsUnique();
        builder.HasIndex(tenant => tenant.AccessMode);

        builder.HasData(new TenantEntity
        {
            Id = DefaultTenants.ManageId,
            Name = "Lumora Manage",
            Slug = "lumora-manage",
            DisplayName = "Lumora Manage",
            Description = "Lumora management portal.",
            AccessMode = TenantAccessMode.Public,
            IsActive = true,
            Metadata = JsonSerializer.SerializeToDocument(new Dictionary<string, string>
            {
                [TenantBranding.IconNameKey] = TenantBranding.BrainCircuit
            }),
            CreatedAt = DefaultTenants.SeedTimestamp,
            UpdatedAt = DefaultTenants.SeedTimestamp
        });
    }
}