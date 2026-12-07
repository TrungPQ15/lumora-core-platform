using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Infrastructure.Configurations;

public class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshTokenEntity>
{
    public void Configure(EntityTypeBuilder<RefreshTokenEntity> builder)
    {
        builder.ToTable(AuthTableNames.RefreshTokens);
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasOne(x => x.User)
          .WithMany(x => x.RefreshTokens)
          .HasForeignKey(x => x.UserId)
          .OnDelete(DeleteBehavior.Cascade);

        builder.Property(x => x.ExpireAt)
          .IsRequired();

        builder.Property(x => x.IsRevoked)
          .IsRequired();

        builder.Property(x => x.CreatedAt)
          .IsRequired();

        builder.Property(x => x.UpdatedAt)
          .IsRequired();
    }

}