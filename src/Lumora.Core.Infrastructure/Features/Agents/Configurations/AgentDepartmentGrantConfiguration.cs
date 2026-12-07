using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentDepartmentGrantConfiguration : IEntityTypeConfiguration<AgentDepartmentGrantEntity>
{
    public void Configure(EntityTypeBuilder<AgentDepartmentGrantEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentDepartmentGrants);
        builder.HasKey(grant => grant.Id);
        builder.Property(grant => grant.Id).ValueGeneratedNever();
        builder.Property(grant => grant.Permissions).IsRequired();
        builder.Property(grant => grant.CreatedAt).IsRequired();
        builder.Property(grant => grant.UpdatedAt).IsRequired();
        builder.HasIndex(grant => new { grant.AgentId, grant.DepartmentId }).IsUnique();
        builder.HasIndex(grant => new { grant.TenantId, grant.DepartmentId });
        builder.HasOne<AgentEntity>().WithMany()
            .HasForeignKey(grant => new { grant.TenantId, grant.AgentId })
            .HasPrincipalKey(agent => new { agent.TenantId, agent.Id })
            .OnDelete(DeleteBehavior.Cascade);
        // Deleting a department removes its invitations.
        builder.HasOne<DepartmentEntity>().WithMany().HasForeignKey(grant => grant.DepartmentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(grant => grant.InvitedByUserId).OnDelete(DeleteBehavior.SetNull);
    }
}
