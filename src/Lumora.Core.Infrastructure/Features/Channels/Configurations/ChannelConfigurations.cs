using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentChannelConfiguration : IEntityTypeConfiguration<AgentChannelEntity>
{
    public void Configure(EntityTypeBuilder<AgentChannelEntity> builder)
    {
        builder.ToTable(ChannelTableNames.Channels);
        builder.HasKey(value => value.Id);
        builder.Property(value => value.Id).ValueGeneratedNever();
        builder.Property(value => value.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(value => value.Name).HasMaxLength(AgentChannelEntity.MaxNameLength).IsRequired();
        builder.Property(value => value.ExternalId).HasMaxLength(100).IsRequired();
        builder.Property(value => value.ProtectedToken).HasMaxLength(4000).IsRequired();
        builder.Property(value => value.WebhookSecret).HasMaxLength(100).IsRequired();
        builder.Property(value => value.LastError).HasMaxLength(500);
        // One bot or Page is connected once: Messenger webhooks are routed by the Page id alone.
        builder.HasIndex(value => new { value.Kind, value.ExternalId }).IsUnique();
        builder.HasIndex(value => new { value.TenantId, value.AgentId });
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(value => value.TenantId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(value => value.Agent).WithMany().HasForeignKey(value => value.AgentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(value => value.OwnerUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<DepartmentEntity>().WithMany().HasForeignKey(value => value.HandoffDepartmentId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}

public sealed class ChannelConversationConfiguration : IEntityTypeConfiguration<ChannelConversationEntity>
{
    public void Configure(EntityTypeBuilder<ChannelConversationEntity> builder)
    {
        builder.ToTable(ChannelTableNames.Conversations);
        builder.HasKey(value => value.Id);
        builder.Property(value => value.Id).ValueGeneratedNever();
        builder.Property(value => value.ExternalUserId).HasMaxLength(100).IsRequired();
        builder.Property(value => value.DisplayName).HasMaxLength(ChannelConversationEntity.MaxDisplayNameLength);
        builder.Property(value => value.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(value => value.HandoffReason).HasMaxLength(ChannelConversationEntity.MaxReasonLength);
        builder.Property(value => value.LastMessagePreview).HasMaxLength(ChannelConversationEntity.MaxPreviewLength).IsRequired();
        builder.Property(value => value.LastMessageKind).HasConversion<string>().HasMaxLength(20);
        builder.Property(value => value.LeaseOwner).HasMaxLength(120);
        builder.HasIndex(value => new { value.ChannelId, value.ExternalUserId }).IsUnique();
        builder.HasIndex(value => new { value.TenantId, value.Status, value.LastMessageAt });
        builder.HasIndex(value => value.ReplyRequestedAt);
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(value => value.TenantId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(value => value.Channel).WithMany().HasForeignKey(value => value.ChannelId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(value => value.AssigneeUserId).OnDelete(DeleteBehavior.SetNull);
    }
}

public sealed class ChannelMessageConfiguration : IEntityTypeConfiguration<ChannelMessageEntity>
{
    public void Configure(EntityTypeBuilder<ChannelMessageEntity> builder)
    {
        builder.ToTable(ChannelTableNames.Messages);
        builder.HasKey(value => value.Id);
        builder.Property(value => value.Id).ValueGeneratedNever();
        builder.Property(value => value.Author).HasConversion<string>().HasMaxLength(20);
        builder.Property(value => value.Delivery).HasConversion<string>().HasMaxLength(20);
        builder.Property(value => value.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(value => value.Text).HasMaxLength(ChannelMessageEntity.MaxTextLength).IsRequired();
        builder.Property(value => value.ExternalMessageId).HasMaxLength(100);
        builder.Property(value => value.Error).HasMaxLength(500);
        builder.HasIndex(value => new { value.ConversationId, value.CreatedAt });
        // A webhook delivered twice stores its message once.
        builder.HasIndex(value => new { value.ConversationId, value.ExternalMessageId }).IsUnique()
            .HasFilter("\"ExternalMessageId\" IS NOT NULL");
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(value => value.TenantId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ChannelConversationEntity>().WithMany().HasForeignKey(value => value.ConversationId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(value => value.StaffUserId).OnDelete(DeleteBehavior.SetNull);
    }
}

public sealed class ChannelConnectLinkConfiguration : IEntityTypeConfiguration<ChannelConnectLinkEntity>
{
    public void Configure(EntityTypeBuilder<ChannelConnectLinkEntity> builder)
    {
        builder.ToTable(ChannelTableNames.ConnectLinks);
        builder.HasKey(value => value.Id);
        builder.Property(value => value.Id).ValueGeneratedNever();
        builder.Property(value => value.TokenHash).HasMaxLength(64).IsRequired();
        // Using or revoking a link updates it only while both are still empty (UPDATE … WHERE "UsedAt" IS NULL AND
        // "RevokedAt" IS NULL), so a link is used once even when two people finish at the same moment.
        builder.Property(value => value.UsedAt).IsConcurrencyToken();
        builder.Property(value => value.RevokedAt).IsConcurrencyToken();
        builder.HasIndex(value => value.TokenHash).IsUnique();
        builder.HasIndex(value => new { value.TenantId, value.AgentId });
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(value => value.TenantId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AgentEntity>().WithMany().HasForeignKey(value => value.AgentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(value => value.CreatedByUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AgentChannelEntity>().WithMany().HasForeignKey(value => value.ChannelId).OnDelete(DeleteBehavior.SetNull);
    }
}

public sealed class ChannelAttachmentConfiguration : IEntityTypeConfiguration<ChannelAttachmentEntity>
{
    public void Configure(EntityTypeBuilder<ChannelAttachmentEntity> builder)
    {
        builder.ToTable(ChannelTableNames.Attachments);
        builder.HasKey(value => value.Id);
        builder.Property(value => value.Id).ValueGeneratedNever();
        builder.Property(value => value.FileName).HasMaxLength(ChannelAttachmentEntity.MaxFileNameLength).IsRequired();
        builder.Property(value => value.ContentType).HasMaxLength(ChannelAttachmentEntity.MaxContentTypeLength).IsRequired();
        builder.Property(value => value.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(value => value.ProviderFileId).HasMaxLength(200);
        builder.HasIndex(value => new { value.ConversationId, value.MessageId });
        builder.HasIndex(value => new { value.TenantId, value.FileId });
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(value => value.TenantId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ChannelConversationEntity>().WithMany().HasForeignKey(value => value.ConversationId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ChannelMessageEntity>().WithMany().HasForeignKey(value => value.MessageId).OnDelete(DeleteBehavior.Cascade);
        // Files are marked deleted, never removed, while a record points at them (as for chat attachments).
        builder.HasOne(value => value.File).WithMany().HasForeignKey(value => new { value.TenantId, value.FileId })
            .HasPrincipalKey(file => new { file.TenantId, file.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(value => value.UploadedByUserId).OnDelete(DeleteBehavior.SetNull);
    }
}
