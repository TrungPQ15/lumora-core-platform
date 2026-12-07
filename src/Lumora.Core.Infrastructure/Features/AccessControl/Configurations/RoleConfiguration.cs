using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Infrastructure.Configurations;

public class RoleConfiguration : IEntityTypeConfiguration<RoleEntity>
{
    public void Configure(EntityTypeBuilder<RoleEntity> builder)
    {
        builder.ToTable(AccessControlTableNames.Roles);
        builder.HasKey(p => p.Id);
        builder.Property(x => x.Id).ValueGeneratedOnAdd();
        builder.Property(p => p.Name).HasMaxLength(100).IsRequired();
        builder.Property(p => p.Description).HasMaxLength(500).IsRequired();
        builder.Property(p => p.IsActive).HasDefaultValue(true);
        builder.Property(p => p.Scope).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Ignore(p => p.IsBuiltIn);
        // Names are unique within a tenant; built-in and platform roles (no tenant) share one namespace.
        builder.HasIndex(p => new { p.TenantId, p.Name }).IsUnique().AreNullsDistinct(false);
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(p => p.TenantId).OnDelete(DeleteBehavior.Cascade);

        var seedTimestamp = new DateTime(2026, 8, 25, 0, 0, 0, DateTimeKind.Utc);
        var tenantRolesTimestamp = new DateTime(2026, 11, 26, 0, 0, 0, DateTimeKind.Utc);

        builder.HasData(
            new RoleEntity
            {
                Id = DefaultRoles.SuperAdminId,
                Name = DefaultRoles.SuperAdmin,
                Description = "Platform administrator: every platform permission, in every workspace.",
                Scope = PermissionScope.Platform,
                CreatedAt = seedTimestamp,
                UpdatedAt = seedTimestamp
            },
            new RoleEntity
            {
                Id = DefaultRoles.MemberId,
                Name = DefaultRoles.Member,
                Description = "Everyone who joins a workspace.",
                Scope = PermissionScope.Tenant,
                CreatedAt = seedTimestamp,
                UpdatedAt = seedTimestamp
            },
            new RoleEntity
            {
                Id = DefaultRoles.OwnerId,
                Name = DefaultRoles.Owner,
                Description = "Every permission in the workspace. Whoever creates a workspace is its owner.",
                Scope = PermissionScope.Tenant,
                CreatedAt = tenantRolesTimestamp,
                UpdatedAt = tenantRolesTimestamp
            },
            new RoleEntity
            {
                Id = DefaultRoles.AdminId,
                Name = DefaultRoles.Admin,
                Description = "Every permission in the workspace except creating and changing roles.",
                Scope = PermissionScope.Tenant,
                CreatedAt = tenantRolesTimestamp,
                UpdatedAt = tenantRolesTimestamp
            });
    }
}
