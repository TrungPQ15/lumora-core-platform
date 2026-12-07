using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class EmailVerificationCodeConfiguration : IEntityTypeConfiguration<EmailVerificationCodeEntity>
{
    public void Configure(EntityTypeBuilder<EmailVerificationCodeEntity> builder)
    {
        builder.ToTable(AuthTableNames.EmailVerificationCodes);
        builder.HasKey(code => code.Id);
        builder.Property(code => code.Id).ValueGeneratedNever();
        builder.Property(code => code.CodeHash).HasMaxLength(64).IsRequired();
        builder.Property(code => code.ExpiresAt).IsRequired();
        builder.Property(code => code.AvailableAt).IsRequired();
        builder.Property(code => code.FailedAttempts).IsRequired();
        builder.Property(code => code.IsUsed).IsRequired();
        builder.Property(code => code.CreatedAt).IsRequired();
        builder.HasIndex(code => new { code.UserId, code.CreatedAt });
        builder.HasOne(code => code.User)
            .WithMany()
            .HasForeignKey(code => code.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
