using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class DeviceSessionConfiguration : IEntityTypeConfiguration<DeviceSessionEntity>
{
    public void Configure(EntityTypeBuilder<DeviceSessionEntity> builder)
    {
        builder.ToTable(AuthTableNames.DeviceSessions);
        builder.HasKey(session => session.Id);
        builder.Property(session => session.Id).ValueGeneratedNever();
        builder.Property(session => session.RefreshTokenHash).HasMaxLength(64).IsRequired();
        builder.Property(session => session.CredentialHash).HasMaxLength(64).IsRequired();
        builder.Property(session => session.DeviceName).HasMaxLength(100).IsRequired();
        builder.HasIndex(session => session.RefreshTokenHash).IsUnique();
        builder.HasIndex(session => new { session.UserId, session.RevokedAt, session.ExpiresAt });
        builder.HasOne(session => session.User).WithMany().HasForeignKey(session => session.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
