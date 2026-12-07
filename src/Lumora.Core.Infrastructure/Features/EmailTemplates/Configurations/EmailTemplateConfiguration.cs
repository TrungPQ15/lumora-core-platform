using Lumora.Core.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class EmailTemplateContentConfiguration : IEntityTypeConfiguration<EmailTemplateContentEntity>
{
    public void Configure(EntityTypeBuilder<EmailTemplateContentEntity> builder)
    {
        builder.ToTable("EmailTemplateContents");
        builder.HasKey(content => content.Id);
        builder.Property(content => content.Id).ValueGeneratedNever();
        builder.Property(content => content.EventKey).HasMaxLength(EmailTemplateContentEntity.MaxEventKeyLength).IsRequired();
        builder.Property(content => content.Language).HasMaxLength(EmailTemplateContentEntity.MaxLanguageLength).IsRequired();
        builder.Property(content => content.DraftSubject).HasMaxLength(EmailTemplateContentEntity.MaxSubjectLength);
        builder.Property(content => content.DraftPreheader).HasMaxLength(EmailTemplateContentEntity.MaxPreheaderLength);
        builder.Property(content => content.DraftBody).HasColumnType("text");
        builder.Property(content => content.PublishedSubject).HasMaxLength(EmailTemplateContentEntity.MaxSubjectLength);
        builder.Property(content => content.PublishedPreheader).HasMaxLength(EmailTemplateContentEntity.MaxPreheaderLength);
        builder.Property(content => content.PublishedBody).HasColumnType("text");
        builder.Ignore(content => content.HasDraft);
        builder.Ignore(content => content.IsPublished);
        // One row per scope, event and language; the platform default has no tenant.
        builder.HasIndex(content => new { content.TenantId, content.EventKey, content.Language }).IsUnique()
            .AreNullsDistinct(false);
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(content => content.TenantId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class EmailTemplateVersionConfiguration : IEntityTypeConfiguration<EmailTemplateVersionEntity>
{
    public void Configure(EntityTypeBuilder<EmailTemplateVersionEntity> builder)
    {
        builder.ToTable("EmailTemplateVersions");
        builder.HasKey(version => version.Id);
        builder.Property(version => version.Id).ValueGeneratedNever();
        builder.Property(version => version.Subject).HasMaxLength(EmailTemplateContentEntity.MaxSubjectLength).IsRequired();
        builder.Property(version => version.Preheader).HasMaxLength(EmailTemplateContentEntity.MaxPreheaderLength);
        builder.Property(version => version.Body).HasColumnType("text").IsRequired();
        builder.HasIndex(version => new { version.ContentId, version.Version }).IsUnique();
        builder.HasOne<EmailTemplateContentEntity>().WithMany().HasForeignKey(version => version.ContentId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
