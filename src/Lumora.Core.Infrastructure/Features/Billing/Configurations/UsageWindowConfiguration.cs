using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class UsageWindowConfiguration : IEntityTypeConfiguration<UsageWindowEntity>
{
    public void Configure(EntityTypeBuilder<UsageWindowEntity> builder)
    {
        builder.ToTable(BillingTableNames.UsageWindows);
        builder.HasKey(value => value.UserId);
        builder.Property(value => value.UserId).ValueGeneratedNever();
        builder.HasOne<UserEntity>().WithOne().HasForeignKey<UsageWindowEntity>(value => value.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
