using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentGroupAttachmentConfiguration : IEntityTypeConfiguration<AgentGroupAttachmentEntity>
{
    public void Configure(EntityTypeBuilder<AgentGroupAttachmentEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentGroupAttachments);
        builder.HasKey(attachment => attachment.Id);
        builder.Property(attachment => attachment.Id).ValueGeneratedNever();
        builder.Property(attachment => attachment.FileName).HasMaxLength(200).IsRequired();
        builder.Property(attachment => attachment.ContentType).HasMaxLength(100).IsRequired();
        builder.Property(attachment => attachment.Status).HasConversion<string>().HasMaxLength(32);
        // Concurrent sends must not attach the same draft to two messages.
        builder.Property<uint>("Version").IsRowVersion();
        // Files are marked deleted, never removed, while a record points at them; storage facts live only there.
        builder.HasOne(x => x.File).WithMany().HasForeignKey(x => new { x.TenantId, x.FileId })
            .HasPrincipalKey(file => new { file.TenantId, file.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(attachment => new
        {
            attachment.TenantId,
            attachment.UserId,
            attachment.GroupId,
            attachment.ConversationId,
            attachment.Status
        });
        builder.HasIndex(attachment => new { attachment.TenantId, attachment.MessageId });
        builder.HasIndex(attachment => new { attachment.CleanupPending, attachment.UploadExpiresAt });
        builder.Property(attachment => attachment.ProviderFileId).HasMaxLength(200);
        builder.HasOne<AgentGroupEntity>().WithMany()
            .HasForeignKey(attachment => new { attachment.TenantId, attachment.GroupId })
            .HasPrincipalKey(group => new { group.TenantId, group.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AgentGroupConversationEntity>().WithMany()
            .HasForeignKey(attachment => new { attachment.TenantId, attachment.ConversationId })
            .HasPrincipalKey(conversation => new { conversation.TenantId, conversation.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(attachment => attachment.Message).WithMany(message => message.Attachments)
            .HasForeignKey(attachment => new { attachment.TenantId, attachment.MessageId })
            .HasPrincipalKey(message => new { message.TenantId, message.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(attachment => attachment.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
