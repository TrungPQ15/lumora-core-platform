using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

/// <summary>A member's roles in one tenant: removed with the membership or with the role.</summary>
public sealed class TenantUserRoleConfiguration : IEntityTypeConfiguration<TenantUserRoleEntity>
{
    public void Configure(EntityTypeBuilder<TenantUserRoleEntity> builder)
    {
        builder.ToTable(AccessControlTableNames.TenantUserRoles);
        builder.HasKey(assignment => new { assignment.TenantUserId, assignment.RoleId });
        builder.Property(assignment => assignment.CreatedAt).IsRequired();
        builder.HasIndex(assignment => assignment.RoleId);

        builder.HasOne(assignment => assignment.TenantUser)
            .WithMany(membership => membership.Roles)
            .HasForeignKey(assignment => assignment.TenantUserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(assignment => assignment.Role)
            .WithMany()
            .HasForeignKey(assignment => assignment.RoleId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
