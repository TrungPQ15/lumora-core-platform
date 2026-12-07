using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class NotificationConfiguration : IEntityTypeConfiguration<NotificationEntity>
{
    public void Configure(EntityTypeBuilder<NotificationEntity> builder)
    {
        builder.ToTable(NotificationTableNames.Notifications);
        builder.HasKey(notification => notification.Id);
        builder.Property(notification => notification.Id).ValueGeneratedNever();
        builder.Property(notification => notification.Type).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(notification => notification.Title).HasMaxLength(200).IsRequired();
        builder.Property(notification => notification.Body).HasMaxLength(2000).IsRequired();
        builder.Property(notification => notification.Metadata).HasColumnType("jsonb");
        builder.Property(notification => notification.CreatedAt).IsRequired();
        builder.HasIndex(notification => new
        {
            notification.UserId,
            notification.TenantId,
            notification.IsRead,
            notification.CreatedAt
        });
        builder.HasOne(notification => notification.User)
            .WithMany()
            .HasForeignKey(notification => notification.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(notification => notification.Tenant)
            .WithMany()
            .HasForeignKey(notification => notification.TenantId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}