using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentGroupConfiguration : IEntityTypeConfiguration<AgentGroupEntity>
{
    public void Configure(EntityTypeBuilder<AgentGroupEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentGroups);
        builder.HasKey(group => group.Id);
        builder.Property(group => group.Id).ValueGeneratedNever();
        builder.Property(group => group.Name).HasMaxLength(120).IsRequired();
        builder.Property(group => group.Description).HasMaxLength(1000).IsRequired();
        builder.Property(group => group.CreatedAt).IsRequired();
        builder.Property(group => group.UpdatedAt).IsRequired();
        builder.HasAlternateKey(group => new { group.TenantId, group.Id });
        builder.HasIndex(group => new { group.TenantId, group.OwnerUserId, group.UpdatedAt });
        builder.HasOne<AgentEntity>().WithMany()
            .HasForeignKey(group => new { group.TenantId, group.CoordinatorAgentId })
            .HasPrincipalKey(agent => new { agent.TenantId, agent.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(group => group.OwnerUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(group => group.Members).WithOne()
            .HasForeignKey(member => new { member.TenantId, member.GroupId })
            .HasPrincipalKey(group => new { group.TenantId, group.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AgentGroupMemberConfiguration : IEntityTypeConfiguration<AgentGroupMemberEntity>
{
    public void Configure(EntityTypeBuilder<AgentGroupMemberEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentGroupMembers);
        builder.HasKey(member => member.Id);
        builder.Property(member => member.Id).ValueGeneratedNever();
        builder.HasIndex(member => new { member.TenantId, member.GroupId, member.AgentId }).IsUnique();
        builder.HasIndex(member => new { member.TenantId, member.AgentId });
        builder.HasOne(member => member.Agent).WithMany()
            .HasForeignKey(member => new { member.TenantId, member.AgentId })
            .HasPrincipalKey(agent => new { agent.TenantId, agent.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AgentGroupConversationConfiguration : IEntityTypeConfiguration<AgentGroupConversationEntity>
{
    public void Configure(EntityTypeBuilder<AgentGroupConversationEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentGroupConversations);
        builder.HasKey(conversation => conversation.Id);
        builder.Property(conversation => conversation.Id).ValueGeneratedNever();
        builder.Property(conversation => conversation.Title).HasMaxLength(200).IsRequired();
        builder.Property(conversation => conversation.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(conversation => conversation.LastMessagePreview).HasMaxLength(200).IsRequired();
        // Sequence numbers are allocated from LastSequence; the row version serializes concurrent appends.
        builder.Property<uint>("Version").IsRowVersion();
        builder.Property(conversation => conversation.CreatedAt).IsRequired();
        builder.Property(conversation => conversation.UpdatedAt).IsRequired();
        builder.HasAlternateKey(conversation => new { conversation.TenantId, conversation.Id });
        builder.HasIndex(conversation => new
        {
            conversation.TenantId,
            conversation.GroupId,
            conversation.UserId,
            conversation.UpdatedAt
        });
        builder.HasOne<AgentGroupEntity>().WithMany()
            .HasForeignKey(conversation => new { conversation.TenantId, conversation.GroupId })
            .HasPrincipalKey(group => new { group.TenantId, group.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(conversation => conversation.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AgentGroupMessageConfiguration : IEntityTypeConfiguration<AgentGroupMessageEntity>
{
    public void Configure(EntityTypeBuilder<AgentGroupMessageEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentGroupMessages);
        builder.HasKey(message => message.Id);
        builder.Property(message => message.Id).ValueGeneratedNever();
        builder.Property(message => message.Sender).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(message => message.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(message => message.AgentName).HasMaxLength(200);
        builder.Property(message => message.Content).HasMaxLength(100_000).IsRequired();
        builder.Property(message => message.CreatedAt).IsRequired();
        builder.HasAlternateKey(message => new { message.TenantId, message.Id });
        builder.HasIndex(message => new { message.TenantId, message.ConversationId, message.Sequence }).IsUnique();
        builder.HasIndex(message => new { message.TenantId, message.ClientRequestId }).IsUnique()
            .HasFilter("\"ClientRequestId\" IS NOT NULL");
        builder.HasOne<AgentGroupConversationEntity>().WithMany()
            .HasForeignKey(message => new { message.TenantId, message.ConversationId })
            .HasPrincipalKey(conversation => new { conversation.TenantId, conversation.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AiModelDeploymentEntity>().WithMany()
            .HasForeignKey(message => message.AiModelDeploymentId).OnDelete(DeleteBehavior.SetNull);
    }
}

public sealed class AgentGroupRunConfiguration : IEntityTypeConfiguration<AgentGroupRunEntity>
{
    public void Configure(EntityTypeBuilder<AgentGroupRunEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentGroupRuns);
        builder.HasKey(run => run.Id);
        builder.HasAlternateKey(run => new { run.TenantId, run.Id });
        builder.Property(run => run.Id).ValueGeneratedNever();
        builder.Property(run => run.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(run => run.Step).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(run => run.NextTask).HasMaxLength(8000);
        builder.Property(run => run.LeaseOwner).HasMaxLength(100);
        builder.Property(run => run.PartialContent).HasMaxLength(8000);
        builder.Property(run => run.ErrorCode).HasMaxLength(64);
        builder.Property(run => run.CreatedAt).IsRequired();
        builder.Property(run => run.UpdatedAt).IsRequired();
        builder.HasIndex(run => new { run.TenantId, run.ConversationId })
            .IsUnique()
            .HasFilter($"\"Status\" IN ('{nameof(AgentGroupRunStatus.Queued)}', '{nameof(AgentGroupRunStatus.Running)}')")
            .HasDatabaseName("IX_AgentGroupRuns_SingleActive");
        builder.HasIndex(run => new { run.TenantId, run.ConversationId, run.CreatedAt });
        builder.HasIndex(run => new { run.Status, run.LeaseExpiresAt });
        builder.HasOne<AgentGroupConversationEntity>().WithMany()
            .HasForeignKey(run => new { run.TenantId, run.ConversationId })
            .HasPrincipalKey(conversation => new { conversation.TenantId, conversation.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AgentGroupParticipantConfiguration : IEntityTypeConfiguration<AgentGroupParticipantEntity>
{
    public void Configure(EntityTypeBuilder<AgentGroupParticipantEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentGroupParticipants);
        builder.HasKey(participant => participant.Id);
        builder.Property(participant => participant.Id).ValueGeneratedNever();
        builder.Property(participant => participant.ProviderConversationId).HasMaxLength(200);
        builder.Property(participant => participant.UpdatedAt).IsRequired();
        builder.HasIndex(participant => new { participant.TenantId, participant.ConversationId, participant.AgentId })
            .IsUnique();
        builder.HasIndex(participant => new { participant.TenantId, participant.AgentId });
        builder.HasOne<AgentGroupConversationEntity>().WithMany()
            .HasForeignKey(participant => new { participant.TenantId, participant.ConversationId })
            .HasPrincipalKey(conversation => new { conversation.TenantId, conversation.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
