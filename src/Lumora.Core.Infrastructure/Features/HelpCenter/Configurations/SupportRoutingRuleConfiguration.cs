using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class SupportRoutingRuleConfiguration : IEntityTypeConfiguration<SupportRoutingRuleEntity>
{
    public void Configure(EntityTypeBuilder<SupportRoutingRuleEntity> builder)
    {
        builder.ToTable(HelpCenterTableNames.SupportRoutingRules);
        builder.HasKey(rule => rule.Id);
        builder.Property(rule => rule.Id).ValueGeneratedNever();
        builder.Property(rule => rule.Category).HasConversion<string>().HasMaxLength(30);
        builder.HasIndex(rule => new { rule.TenantId, rule.Category }).IsUnique();
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(rule => rule.TenantId).OnDelete(DeleteBehavior.Cascade);
        // A rule whose person or department is deleted is removed with it.
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(rule => rule.AssigneeUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<DepartmentEntity>().WithMany().HasForeignKey(rule => rule.AssigneeDepartmentId).OnDelete(DeleteBehavior.Cascade);
    }
}
