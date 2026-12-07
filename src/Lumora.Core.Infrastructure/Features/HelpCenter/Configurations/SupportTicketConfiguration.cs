using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class SupportTicketConfiguration : IEntityTypeConfiguration<SupportTicketEntity>
{
    public void Configure(EntityTypeBuilder<SupportTicketEntity> builder)
    {
        builder.ToTable(HelpCenterTableNames.SupportTickets);
        builder.HasKey(value => value.Id);
        builder.Property(value => value.Id).ValueGeneratedNever();
        builder.Property(value => value.Subject).HasMaxLength(160).IsRequired();
        builder.Property(value => value.Category).HasConversion<string>().HasMaxLength(30);
        builder.Property(value => value.Status).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(value => new { value.TenantId, value.Status, value.LastMessageAt });
        builder.HasIndex(value => new { value.TenantId, value.RequesterUserId, value.LastMessageAt });
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(value => value.TenantId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(value => value.Requester).WithMany().HasForeignKey(value => value.RequesterUserId)
            .OnDelete(DeleteBehavior.Cascade);
        // An owner that leaves (account or department deleted) leaves the request unassigned.
        builder.HasOne(value => value.AssigneeUser).WithMany().HasForeignKey(value => value.AssigneeUserId)
            .OnDelete(DeleteBehavior.SetNull);
        builder.HasOne(value => value.AssigneeDepartment).WithMany().HasForeignKey(value => value.AssigneeDepartmentId)
            .OnDelete(DeleteBehavior.SetNull);
        builder.HasIndex(value => new { value.TenantId, value.AssigneeUserId });
        builder.HasIndex(value => new { value.TenantId, value.AssigneeDepartmentId });
        builder.HasMany(value => value.Messages).WithOne().HasForeignKey(value => value.TicketId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
