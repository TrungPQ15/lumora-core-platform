using Lumora.Core.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class EmailSettingsConfiguration : IEntityTypeConfiguration<EmailSettingsEntity>
{
    public void Configure(EntityTypeBuilder<EmailSettingsEntity> builder)
    {
        builder.ToTable("EmailSettings");
        builder.HasKey(settings => settings.TenantId);
        builder.Property(settings => settings.FromName).HasMaxLength(EmailSettingsEntity.MaxFromNameLength);
        builder.Property(settings => settings.FromLocalPart).HasMaxLength(EmailSettingsEntity.MaxLocalPartLength);
        builder.Property(settings => settings.FromDomain).HasMaxLength(EmailSettingsEntity.MaxDomainLength);
        builder.Property(settings => settings.ReplyTo).HasMaxLength(EmailSettingsEntity.MaxAddressLength);
        builder.Property(settings => settings.AccentColor).HasMaxLength(7);
        builder.Property(settings => settings.SupportEmail).HasMaxLength(EmailSettingsEntity.MaxAddressLength);
        builder.Property(settings => settings.FooterText).HasMaxLength(EmailSettingsEntity.MaxFooterLength);
        builder.Property(settings => settings.TestRecipient).HasMaxLength(EmailSettingsEntity.MaxAddressLength);
        builder.HasOne<TenantEntity>().WithOne().HasForeignKey<EmailSettingsEntity>(settings => settings.TenantId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class EmailSuppressionConfiguration : IEntityTypeConfiguration<EmailSuppressionEntity>
{
    public void Configure(EntityTypeBuilder<EmailSuppressionEntity> builder)
    {
        builder.ToTable("EmailSuppressions");
        builder.HasKey(suppression => suppression.Id);
        builder.Property(suppression => suppression.Id).ValueGeneratedNever();
        builder.Property(suppression => suppression.Email).HasMaxLength(EmailSettingsEntity.MaxAddressLength).IsRequired();
        builder.Property(suppression => suppression.Note).HasMaxLength(EmailSuppressionEntity.MaxNoteLength);
        builder.HasIndex(suppression => new { suppression.TenantId, suppression.Email }).IsUnique();
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(suppression => suppression.TenantId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class EmailLayoutVersionConfiguration : IEntityTypeConfiguration<EmailLayoutVersionEntity>
{
    public void Configure(EntityTypeBuilder<EmailLayoutVersionEntity> builder)
    {
        builder.ToTable("EmailLayoutVersions");
        builder.HasKey(version => version.Id);
        builder.Property(version => version.Id).ValueGeneratedNever();
        builder.Property(version => version.Html).HasColumnType("text").IsRequired();
        builder.Property(version => version.Note).HasMaxLength(EmailLayoutVersionEntity.MaxNoteLength);
        builder.HasIndex(version => version.Version).IsUnique();
    }
}

public sealed class EmailDeliveryConfiguration : IEntityTypeConfiguration<EmailDeliveryEntity>
{
    public void Configure(EntityTypeBuilder<EmailDeliveryEntity> builder)
    {
        builder.ToTable("EmailDeliveries");
        builder.HasKey(delivery => delivery.Id);
        builder.Property(delivery => delivery.Id).ValueGeneratedNever();
        builder.Property(delivery => delivery.EventKey).HasMaxLength(EmailDeliveryEntity.MaxEventKeyLength).IsRequired();
        builder.Property(delivery => delivery.Language).HasMaxLength(10).IsRequired();
        builder.Property(delivery => delivery.Recipient).HasMaxLength(EmailSettingsEntity.MaxAddressLength).IsRequired();
        builder.Property(delivery => delivery.SentTo).HasMaxLength(EmailSettingsEntity.MaxAddressLength);
        builder.Property(delivery => delivery.Subject).HasMaxLength(EmailDeliveryEntity.MaxSubjectLength).IsRequired();
        builder.Property(delivery => delivery.Reason).HasMaxLength(EmailDeliveryEntity.MaxReasonLength);
        builder.Property(delivery => delivery.Detail).HasMaxLength(EmailDeliveryEntity.MaxDetailLength);
        builder.HasIndex(delivery => new { delivery.TenantId, delivery.CreatedAt });
        builder.HasIndex(delivery => new { delivery.TenantId, delivery.Status, delivery.CreatedAt });
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(delivery => delivery.TenantId).OnDelete(DeleteBehavior.Cascade);
    }
}
