using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentChatAttachmentConfiguration : IEntityTypeConfiguration<AgentChatAttachmentEntity>
{
    public void Configure(EntityTypeBuilder<AgentChatAttachmentEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentChatAttachments);
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.FileName).HasMaxLength(200).IsRequired();
        builder.Property(x => x.ContentType).HasMaxLength(100).IsRequired();
        builder.Property(x => x.ProviderFileId).HasMaxLength(128);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
        builder.Property(x => x.Metadata).HasColumnType("jsonb");
        builder.Property<uint>("Version").IsRowVersion();
        // Files are marked deleted, never removed, while a record points at them; storage facts live only there.
        builder.HasOne(x => x.File).WithMany().HasForeignKey(x => new { x.TenantId, x.FileId })
            .HasPrincipalKey(file => new { file.TenantId, file.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.TenantId, x.UserId, x.AgentId, x.SessionId, x.Status });
        builder.HasIndex(x => new { x.CleanupPending, x.UploadExpiresAt });
        builder.HasOne<AgentEntity>().WithMany().HasForeignKey(x => new { x.TenantId, x.AgentId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Session).WithMany(x => x.Attachments)
            .HasForeignKey(x => new { x.TenantId, x.SessionId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Message).WithMany(x => x.Attachments)
            .HasForeignKey(x => new { x.TenantId, x.SessionId, x.MessageId })
            .HasPrincipalKey(x => new { x.TenantId, x.SessionId, x.Id }).OnDelete(DeleteBehavior.Cascade);
    }
}
