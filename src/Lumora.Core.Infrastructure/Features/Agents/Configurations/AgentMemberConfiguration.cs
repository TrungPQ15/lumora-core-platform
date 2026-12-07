using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentMemberConfiguration : IEntityTypeConfiguration<AgentMemberEntity>
{
    public void Configure(EntityTypeBuilder<AgentMemberEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentMembers);
        builder.HasKey(member => member.Id);
        builder.Property(member => member.Id).ValueGeneratedNever();
        builder.Property(member => member.Permissions).IsRequired();
        builder.Property(member => member.CreatedAt).IsRequired();
        builder.Property(member => member.UpdatedAt).IsRequired();
        builder.HasIndex(member => new { member.AgentId, member.UserId }).IsUnique();
        builder.HasIndex(member => new { member.TenantId, member.UserId });
        builder.HasOne<AgentEntity>().WithMany()
            .HasForeignKey(member => new { member.TenantId, member.AgentId })
            .HasPrincipalKey(agent => new { agent.TenantId, agent.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(member => member.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(member => member.InvitedByUserId).OnDelete(DeleteBehavior.SetNull);
    }
}
