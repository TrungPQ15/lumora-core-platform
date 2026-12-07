using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class TenantUserConfiguration : IEntityTypeConfiguration<TenantUserEntity>
{
    public void Configure(EntityTypeBuilder<TenantUserEntity> builder)
    {
        builder.ToTable(TenantTableNames.TenantUsers);
        builder.HasKey(tenantUser => tenantUser.Id);
        builder.Property(tenantUser => tenantUser.Id).ValueGeneratedNever();
        builder.Property(tenantUser => tenantUser.TenantId).IsRequired();
        builder.Property(tenantUser => tenantUser.UserId).IsRequired();
        builder.Property(tenantUser => tenantUser.Status)
            .HasConversion(
                status => status.ToString().ToUpperInvariant(),
                value => Enum.Parse<TenantUserStatus>(value, ignoreCase: true))
            .HasMaxLength(16)
            .IsRequired();
        builder.Property(tenantUser => tenantUser.IsDefault).IsRequired();
        builder.Property(tenantUser => tenantUser.Metadata).HasColumnType("jsonb");
        builder.Property(tenantUser => tenantUser.CreatedAt).IsRequired();
        builder.Property(tenantUser => tenantUser.UpdatedAt).IsRequired();
        builder.HasIndex(tenantUser => new { tenantUser.TenantId, tenantUser.UserId }).IsUnique();
        builder.HasIndex(tenantUser => tenantUser.TenantId);
        builder.HasIndex(tenantUser => tenantUser.UserId);
        builder.HasIndex(tenantUser => tenantUser.Status);

        builder.HasOne(tenantUser => tenantUser.Tenant)
            .WithMany(tenant => tenant.TenantUsers)
            .HasForeignKey(tenantUser => tenantUser.TenantId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(tenantUser => tenantUser.User)
            .WithMany()
            .HasForeignKey(tenantUser => tenantUser.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}