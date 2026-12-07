using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentChatSessionConfiguration : IEntityTypeConfiguration<AgentChatSessionEntity>
{
    public void Configure(EntityTypeBuilder<AgentChatSessionEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentChatSessions);
        builder.HasKey(session => session.Id);
        builder.Property(session => session.Id).ValueGeneratedNever();
        builder.Property(session => session.TenantId).IsRequired();
        builder.Property(session => session.AgentId).IsRequired();
        builder.Property(session => session.Inputs).HasColumnType("jsonb");
        builder.Property(session => session.UserId).IsRequired();
        builder.Property(session => session.Title).HasMaxLength(200).IsRequired();
        builder.Property(session => session.Status).HasConversion<string>().HasMaxLength(32);
        builder.Property(session => session.State).HasConversion<string>().HasMaxLength(32).HasDefaultValue(AgentSessionState.Idle);
        builder.Property(session => session.Origin).HasConversion<string>().HasMaxLength(32).HasDefaultValue(AgentSessionOrigin.Chat);
        builder.Property(session => session.PendingCall).HasColumnType("jsonb");
        builder.Property(session => session.Output).HasColumnType("jsonb");
        builder.HasIndex(session => new { session.TenantId, session.AgentId, session.Origin, session.UpdatedAt });
        builder.Property(session => session.StorageMode).HasConversion<string>().HasMaxLength(32);
        builder.Property(session => session.LastMessagePreview).HasMaxLength(200);
        builder.Property(session => session.Metadata).HasColumnType("jsonb");
        builder.HasOne<AiModelDeploymentEntity>().WithMany()
            .HasForeignKey(session => session.AiModelDeploymentId).OnDelete(DeleteBehavior.SetNull);
        builder.Property<uint>("Version").IsRowVersion();
        builder.Property(session => session.ProviderConversationId).HasMaxLength(200).IsRequired();
        builder.Property(session => session.ProviderAgentName).HasMaxLength(200).IsRequired();
        builder.Property(session => session.ProviderAgentVersion).HasMaxLength(64);
        builder.Property(session => session.CreatedAt).IsRequired();
        builder.Property(session => session.UpdatedAt).IsRequired();

        builder.HasAlternateKey(session => new { session.TenantId, session.Id });
        builder.HasIndex(session => new
        {
            session.TenantId,
            session.AgentId,
            session.UserId,
            session.UpdatedAt
        });
        // Empty means no provider conversation (never started, or deleted at the provider): only real ids are unique.
        builder.HasIndex(session => session.ProviderConversationId).IsUnique().HasFilter("\"ProviderConversationId\" <> ''");

        builder.HasOne(session => session.Agent)
            .WithMany()
            .HasForeignKey(session => new { session.TenantId, session.AgentId })
            .HasPrincipalKey(agent => new { agent.TenantId, agent.Id })
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(session => session.User)
            .WithMany()
            .HasForeignKey(session => session.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}