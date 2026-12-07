using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class UserInvitationConfiguration : IEntityTypeConfiguration<UserInvitationEntity>
{
    public void Configure(EntityTypeBuilder<UserInvitationEntity> builder)
    {
        builder.ToTable(AuthTableNames.UserInvitations);
        builder.HasKey(invitation => invitation.Id);
        builder.Property(invitation => invitation.Id).ValueGeneratedNever();
        builder.Property(invitation => invitation.Email).HasMaxLength(150).IsRequired();
        builder.Property(invitation => invitation.TokenHash).HasMaxLength(64).IsRequired();
        builder.Property(invitation => invitation.ProtectedToken).HasMaxLength(2048);
        builder.Property(invitation => invitation.PortalOrigin).HasMaxLength(2048).IsRequired();
        builder.HasIndex(invitation => new { invitation.TenantId, invitation.Email }).IsUnique();
        builder.HasIndex(invitation => invitation.TokenHash).IsUnique();
        builder.HasIndex(invitation => invitation.RequestedAt)
            .HasFilter("\"QueuedAt\" IS NULL AND \"AcceptedAt\" IS NULL");
        builder.HasOne(invitation => invitation.Tenant).WithMany()
            .HasForeignKey(invitation => invitation.TenantId).OnDelete(DeleteBehavior.Cascade);
    }
}
