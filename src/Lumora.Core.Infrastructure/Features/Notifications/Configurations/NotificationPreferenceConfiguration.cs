using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class NotificationPreferenceConfiguration : IEntityTypeConfiguration<NotificationPreferenceEntity>
{
    public void Configure(EntityTypeBuilder<NotificationPreferenceEntity> builder)
    {
        builder.ToTable(NotificationTableNames.NotificationPreferences);
        builder.HasKey(preference => preference.UserId);
        builder.Property(preference => preference.InAppEnabled).IsRequired();
        builder.Property(preference => preference.EmailEnabled).IsRequired();
        builder.Property(preference => preference.UpdatedAt).IsRequired();
        builder.HasOne(preference => preference.User)
            .WithMany()
            .HasForeignKey(preference => preference.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}