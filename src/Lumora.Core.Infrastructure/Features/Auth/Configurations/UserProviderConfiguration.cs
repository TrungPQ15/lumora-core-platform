using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Infrastructure.Configurations;

public class UserProviderConfiguration : IEntityTypeConfiguration<UserProviderEntity>
{
    public void Configure(EntityTypeBuilder<UserProviderEntity> builder)
    {
        builder.ToTable(AuthTableNames.UserProviders);
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.HasOne(x => x.User)
          .WithMany(x => x.UserProvider)
          .HasForeignKey(x => x.UserId)
          .OnDelete(DeleteBehavior.Cascade);

        builder.Property(x => x.Provider)
          .HasMaxLength(250);

        builder.Property(x => x.ProviderUserId)
          .HasMaxLength(250);

        builder.Property(x => x.ProviderEmail)
          .HasMaxLength(250);

        builder.Property(x => x.ProviderDisplayName)
          .HasMaxLength(250);


        builder.Property(x => x.IsEmailVerified)
          .IsRequired();

        builder.Property(x => x.CreatedAt)
          .IsRequired();

        builder.Property(x => x.UpdatedAt)
          .IsRequired();

        // One account per provider identity, and at most one link per provider for each user.
        builder.HasIndex(x => new { x.Provider, x.ProviderUserId })
          .IsUnique();
        builder.HasIndex(x => new { x.UserId, x.Provider })
          .IsUnique();
    }

}