using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentOntologyPackConfiguration : IEntityTypeConfiguration<AgentOntologyPackEntity>
{
    public void Configure(EntityTypeBuilder<AgentOntologyPackEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentOntologyPacks);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.TenantId).IsRequired();
        builder.Property(item => item.AgentId).IsRequired();
        builder.Property(item => item.PackId).IsRequired();
        builder.Property(item => item.ActionTypes).HasColumnType("text[]");
        builder.Property(item => item.CreatedAt).IsRequired();
        builder.HasIndex(item => new { item.TenantId, item.AgentId, item.PackId }).IsUnique();
        builder.HasIndex(item => new { item.TenantId, item.PackId });
        builder.HasOne(item => item.Agent)
            .WithMany(agent => agent.Ontologies)
            .HasForeignKey(item => new { item.TenantId, item.AgentId })
            .HasPrincipalKey(agent => new { agent.TenantId, agent.Id })
            .OnDelete(DeleteBehavior.Cascade);
        // Packs are archived, and purging one removes its rows here first.
        builder.HasOne(item => item.Pack)
            .WithMany()
            .HasForeignKey(item => new { item.TenantId, item.PackId })
            .HasPrincipalKey(pack => new { pack.TenantId, pack.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(item => item.Version)
            .WithMany()
            .HasForeignKey(item => new { item.TenantId, item.VersionId })
            .HasPrincipalKey(version => new { version.TenantId, version.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
