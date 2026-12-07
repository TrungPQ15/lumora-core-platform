using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class TenantDomainConfiguration : IEntityTypeConfiguration<TenantDomainEntity>
{
    public void Configure(EntityTypeBuilder<TenantDomainEntity> builder)
    {
        builder.ToTable(TenantTableNames.TenantDomains);
        builder.HasKey(domain => domain.Id);
        builder.Property(domain => domain.Id).ValueGeneratedNever();
        builder.Property(domain => domain.TenantId).IsRequired();
        builder.Property(domain => domain.HostName).HasMaxLength(253).IsRequired();
        builder.Property(domain => domain.IsPrimary).IsRequired();
        builder.Property(domain => domain.IsActive).IsRequired();
        builder.Property(domain => domain.Metadata).HasColumnType("jsonb");
        builder.Property(domain => domain.CreatedAt).IsRequired();
        builder.Property(domain => domain.UpdatedAt).IsRequired();
        builder.HasIndex(domain => domain.HostName).IsUnique();
        builder.HasIndex(domain => domain.TenantId);

        builder.HasOne(domain => domain.Tenant)
            .WithMany(tenant => tenant.Domains)
            .HasForeignKey(domain => domain.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasData(new TenantDomainEntity
        {
            Id = DefaultTenants.ManageDomainId,
            TenantId = DefaultTenants.ManageId,
            HostName = "http://localhost:3000",
            IsPrimary = true,
            IsActive = true,
            CreatedAt = DefaultTenants.SeedTimestamp,
            UpdatedAt = DefaultTenants.SeedTimestamp
        });
    }
}