using Lumora.Core.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Features.Agents.Configurations;

public sealed class AgentSessionEventConfiguration : IEntityTypeConfiguration<AgentSessionEventEntity>
{
    public void Configure(EntityTypeBuilder<AgentSessionEventEntity> builder)
    {
        builder.ToTable("AgentSessionEvents");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Type).HasMaxLength(64).IsRequired();
        builder.Property(item => item.Actor).HasMaxLength(32).IsRequired();
        builder.Property(item => item.Payload).HasColumnType("jsonb");
        builder.HasIndex(item => new { item.SessionId, item.Sequence }).IsUnique();
        builder.HasIndex(item => new { item.TenantId, item.SessionId });
        builder.HasOne<AgentChatSessionEntity>().WithMany().HasForeignKey(item => item.SessionId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AgentVersionConfiguration : IEntityTypeConfiguration<AgentVersionEntity>
{
    public void Configure(EntityTypeBuilder<AgentVersionEntity> builder)
    {
        builder.ToTable("AgentVersions");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Snapshot).HasColumnType("jsonb").IsRequired();
        builder.HasIndex(item => new { item.AgentId, item.Number }).IsUnique();
        builder.HasIndex(item => new { item.TenantId, item.AgentId });
        builder.HasOne<AgentEntity>().WithMany().HasForeignKey(item => item.AgentId).OnDelete(DeleteBehavior.Cascade);
    }
}
