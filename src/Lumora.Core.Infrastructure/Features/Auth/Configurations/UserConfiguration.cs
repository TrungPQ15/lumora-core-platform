using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Infrastructure.Configurations;

public class UserConfiguration : IEntityTypeConfiguration<UserEntity>
{
    public void Configure(EntityTypeBuilder<UserEntity> builder)
    {
        builder.ToTable(AuthTableNames.Users);
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Email)
          .IsRequired()
          .HasMaxLength(150);

        builder.HasIndex(x => x.Email).IsUnique();

        builder.Property(x => x.FirstName)
          .HasMaxLength(250);

        builder.Property(x => x.MiddleName)
          .HasMaxLength(250);

        builder.Property(x => x.LastName)
          .HasMaxLength(250);

        builder.Property(x => x.FullName)
          .HasComputedColumnSql(
            """NULLIF(BTRIM(COALESCE("FirstName", '') || ' ' || COALESCE("LastName", '')), '')""",
            stored: true);

        builder.Property(x => x.AvatarBlobContainer).HasMaxLength(63);
        builder.Property(x => x.AvatarBlobName).HasMaxLength(1024);
        builder.Property(x => x.PasswordHash)
          .HasMaxLength(100);

        builder.Property(x => x.IsVerified)
          .IsRequired();

        builder.Property(x => x.IsActive)
          .IsRequired();

        builder.Property(x => x.TwoFactorSecretProtected)
          .HasMaxLength(2048);
        builder.Property(x => x.TwoFactorPendingSecretProtected)
          .HasMaxLength(2048);
        builder.Property(x => x.TwoFactorChallengeHash)
          .HasMaxLength(64);

        builder.HasIndex(x => x.TwoFactorChallengeHash)
          .IsUnique();

        builder.Property(x => x.CreatedAt)
          .IsRequired();

        builder.Property(x => x.UpdatedAt)
          .IsRequired();
    }
}