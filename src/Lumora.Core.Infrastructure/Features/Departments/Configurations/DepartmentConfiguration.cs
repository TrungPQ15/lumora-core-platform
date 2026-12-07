using Lumora.Core.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class DepartmentConfiguration : IEntityTypeConfiguration<DepartmentEntity>
{
    public void Configure(EntityTypeBuilder<DepartmentEntity> builder)
    {
        builder.ToTable("Departments");
        builder.HasKey(department => department.Id);
        builder.Property(department => department.Id).ValueGeneratedNever();
        builder.Property(department => department.Name).HasMaxLength(DepartmentEntity.MaxNameLength).IsRequired();
        builder.Property(department => department.Description).HasMaxLength(DepartmentEntity.MaxDescriptionLength);
        builder.HasIndex(department => new { department.TenantId, department.ParentId });
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(department => department.TenantId)
            .OnDelete(DeleteBehavior.Cascade);
        // A parent cannot be deleted while it has children (checked by the service; Restrict guards the database).
        builder.HasOne<DepartmentEntity>().WithMany().HasForeignKey(department => department.ParentId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class DepartmentMemberConfiguration : IEntityTypeConfiguration<DepartmentMemberEntity>
{
    public void Configure(EntityTypeBuilder<DepartmentMemberEntity> builder)
    {
        builder.ToTable("DepartmentMembers");
        builder.HasKey(member => new { member.DepartmentId, member.UserId });
        // A person belongs to at most one department per tenant; moving someone is a transfer.
        builder.HasIndex(member => new { member.TenantId, member.UserId }).IsUnique();
        builder.HasOne<DepartmentEntity>().WithMany().HasForeignKey(member => member.DepartmentId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(member => member.User).WithMany().HasForeignKey(member => member.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
