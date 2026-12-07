using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentChatMessageConfiguration : IEntityTypeConfiguration<AgentChatMessageEntity>
{
    public void Configure(EntityTypeBuilder<AgentChatMessageEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentChatMessages);
        builder.HasKey(message => message.Id);
        builder.Property(message => message.Id).ValueGeneratedNever();
        builder.Property(message => message.TenantId).IsRequired();
        builder.Property(message => message.SessionId).IsRequired();
        builder.Property(message => message.Role).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(message => message.Content).HasMaxLength(100_000).IsRequired();
        builder.Property(message => message.Format).HasConversion<string>().HasMaxLength(32);
        builder.Property(message => message.Kind).HasConversion<string>().HasMaxLength(32).HasDefaultValue(AgentChatMessageKind.Message);
        builder.Property(message => message.StorageMode).HasConversion<string>().HasMaxLength(32);
        builder.Property(message => message.Metadata).HasColumnType("jsonb");
        builder.Property(message => message.Feedback).HasConversion<string>().HasMaxLength(16);
        builder.HasAlternateKey(message => new { message.TenantId, message.SessionId, message.Id });
        builder.HasOne<AiModelDeploymentEntity>().WithMany()
            .HasForeignKey(message => message.AiModelDeploymentId).OnDelete(DeleteBehavior.SetNull);
        builder.Property(message => message.CreatedAt).IsRequired();

        builder.HasIndex(message => new { message.TenantId, message.SessionId, message.CreatedAt });

        builder.HasOne(message => message.Session)
            .WithMany(session => session.Messages)
            .HasForeignKey(message => new { message.TenantId, message.SessionId })
            .HasPrincipalKey(session => new { session.TenantId, session.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}