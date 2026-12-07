using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentRunConfiguration : IEntityTypeConfiguration<AgentRunEntity>
{
    public void Configure(EntityTypeBuilder<AgentRunEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentRuns, table =>
        {
            table.HasCheckConstraint(
                AgentConstraintNames.RunCountersNonNegative,
                "\"ModelCallCount\" >= 0 AND (\"InputTokenCount\" IS NULL OR \"InputTokenCount\" >= 0) AND " +
                "(\"OutputTokenCount\" IS NULL OR \"OutputTokenCount\" >= 0)");
            // A run belongs to a chat thread (with its messages) or to a group conversation (with its message), never both.
            table.HasCheckConstraint(
                AgentConstraintNames.RunInOnePlace,
                "(\"SessionId\" IS NULL) <> (\"GroupConversationId\" IS NULL) AND " +
                "(\"SessionId\" IS NOT NULL OR (\"UserMessageId\" IS NULL AND \"AssistantMessageId\" IS NULL)) AND " +
                "(\"GroupConversationId\" IS NOT NULL OR \"GroupMessageId\" IS NULL)");
        });
        builder.HasKey(run => run.Id);
        builder.Property(run => run.Id).ValueGeneratedNever();
        builder.HasAlternateKey(run => new { run.TenantId, run.Id });
        builder.Property(run => run.TenantId).IsRequired();
        builder.Property(run => run.AgentId).IsRequired();
        builder.Property(run => run.UserId).IsRequired();
        builder.Property(run => run.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(run => run.PolicyVersion).HasMaxLength(AgentRunFieldLimits.PolicyVersion);
        builder.Property(run => run.ErrorCode).HasMaxLength(AgentRunFieldLimits.ErrorCode);
        builder.Property(run => run.CorrelationId).HasMaxLength(AgentRunFieldLimits.CorrelationId).IsRequired();
        builder.Property(run => run.Citations).HasColumnType("jsonb");
        builder.Property(run => run.StartedAt).IsRequired();

        builder.Property(run => run.LegacyOntologyPackVersionId).HasColumnName("OntologyPackVersionId");
        builder.Property(run => run.OntologyPackVersionIds).HasColumnType("uuid[]").IsRequired();

        // Published versions are never deleted, so a run's version reference stays valid.
        builder.HasOne<OntologyPackVersionEntity>().WithMany()
            .HasForeignKey(run => new { run.TenantId, run.LegacyOntologyPackVersionId })
            .HasPrincipalKey(version => new { version.TenantId, version.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(run => run.Session)
            .WithMany(session => session.Runs)
            .HasForeignKey(run => new { run.TenantId, run.SessionId })
            .HasPrincipalKey(session => new { session.TenantId, session.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AgentChatMessageEntity>().WithMany()
            .HasForeignKey(run => new { run.TenantId, run.SessionId, run.UserMessageId })
            .HasPrincipalKey(message => new { message.TenantId, message.SessionId, message.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AgentChatMessageEntity>().WithMany()
            .HasForeignKey(run => new { run.TenantId, run.SessionId, run.AssistantMessageId })
            .HasPrincipalKey(message => new { message.TenantId, message.SessionId, message.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AiModelDeploymentEntity>().WithMany()
            .HasForeignKey(run => run.AiModelDeploymentId)
            .OnDelete(DeleteBehavior.Cascade);

        // Group runs: deleting the conversation deletes its traces; a message keeps its trace until then.
        builder.HasOne<AgentGroupConversationEntity>().WithMany()
            .HasForeignKey(run => new { run.TenantId, run.GroupConversationId })
            .HasPrincipalKey(conversation => new { conversation.TenantId, conversation.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AgentGroupMessageEntity>().WithMany()
            .HasForeignKey(run => new { run.TenantId, run.GroupMessageId })
            .HasPrincipalKey(message => new { message.TenantId, message.Id })
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(run => new { run.TenantId, run.SessionId, run.StartedAt });
        builder.HasIndex(run => new { run.TenantId, run.GroupMessageId })
            .IsUnique()
            .HasFilter("\"GroupMessageId\" IS NOT NULL");
        builder.HasIndex(run => new { run.TenantId, run.AssistantMessageId })
            .IsUnique()
            .HasFilter("\"AssistantMessageId\" IS NOT NULL");
    }
}

public sealed class AgentRunStepConfiguration : IEntityTypeConfiguration<AgentRunStepEntity>
{
    public void Configure(EntityTypeBuilder<AgentRunStepEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentRunSteps, table => table.HasCheckConstraint(
            AgentConstraintNames.RunStepSequencePositive, "\"Sequence\" > 0"));
        builder.HasKey(step => step.Id);
        builder.Property(step => step.Id).ValueGeneratedNever();
        builder.Property(step => step.TenantId).IsRequired();
        builder.Property(step => step.RunId).IsRequired();
        builder.Property(step => step.Kind).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(step => step.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(step => step.Name).HasMaxLength(AgentRunFieldLimits.StepName).IsRequired();
        builder.Property(step => step.ProviderCallId).HasMaxLength(AgentRunFieldLimits.ProviderCallId);
        builder.Property(step => step.InputSummary).HasMaxLength(AgentRunFieldLimits.InputSummary).IsRequired();
        builder.Property(step => step.Input).HasMaxLength(AgentRunFieldLimits.Payload);
        builder.Property(step => step.Output).HasMaxLength(AgentRunFieldLimits.Payload);
        builder.Property(step => step.ErrorCode).HasMaxLength(AgentRunFieldLimits.ErrorCode);
        builder.Property(step => step.StartedAt).IsRequired();

        builder.HasOne(step => step.Run)
            .WithMany(run => run.Steps)
            .HasForeignKey(step => new { step.TenantId, step.RunId })
            .HasPrincipalKey(run => new { run.TenantId, run.Id })
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(step => new { step.TenantId, step.RunId, step.Sequence }).IsUnique();
    }
}
