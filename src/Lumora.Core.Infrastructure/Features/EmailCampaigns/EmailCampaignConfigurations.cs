using Lumora.Core.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class EmailCampaignConfiguration : IEntityTypeConfiguration<EmailCampaignEntity>
{
    public void Configure(EntityTypeBuilder<EmailCampaignEntity> builder)
    {
        builder.ToTable("EmailCampaigns");
        builder.HasKey(campaign => campaign.Id);
        builder.Property(campaign => campaign.Id).ValueGeneratedNever();
        builder.Property(campaign => campaign.Name).HasMaxLength(EmailCampaignEntity.MaxNameLength).IsRequired();
        builder.Property(campaign => campaign.TemplateKey).HasMaxLength(EmailCampaignEntity.MaxTemplateKeyLength).IsRequired();
        builder.Property(campaign => campaign.LeaseOwner).HasMaxLength(EmailCampaignEntity.MaxLeaseOwnerLength);
        builder.HasIndex(campaign => new { campaign.TenantId, campaign.CreatedAt });
        // The worker looks for campaigns that are due (scheduled or sending).
        builder.HasIndex(campaign => new { campaign.Status, campaign.ScheduledAt });
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(campaign => campaign.TenantId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class EmailCampaignRecipientConfiguration : IEntityTypeConfiguration<EmailCampaignRecipientEntity>
{
    public void Configure(EntityTypeBuilder<EmailCampaignRecipientEntity> builder)
    {
        builder.ToTable("EmailCampaignRecipients");
        builder.HasKey(recipient => recipient.Id);
        builder.Property(recipient => recipient.Id).ValueGeneratedNever();
        builder.Property(recipient => recipient.Email).HasMaxLength(EmailSettingsEntity.MaxAddressLength).IsRequired();
        builder.Property(recipient => recipient.Name).HasMaxLength(200);
        builder.Property(recipient => recipient.Reason).HasMaxLength(EmailCampaignRecipientEntity.MaxReasonLength);
        builder.Property(recipient => recipient.Detail).HasMaxLength(EmailCampaignRecipientEntity.MaxDetailLength);
        builder.HasIndex(recipient => new { recipient.CampaignId, recipient.UserId }).IsUnique();
        builder.HasIndex(recipient => new { recipient.CampaignId, recipient.Status });
        builder.HasOne<EmailCampaignEntity>().WithMany().HasForeignKey(recipient => recipient.CampaignId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(recipient => recipient.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class EmailCampaignOptOutConfiguration : IEntityTypeConfiguration<EmailCampaignOptOutEntity>
{
    public void Configure(EntityTypeBuilder<EmailCampaignOptOutEntity> builder)
    {
        builder.ToTable("EmailCampaignOptOuts");
        builder.HasKey(optOut => new { optOut.TenantId, optOut.UserId });
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(optOut => optOut.TenantId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(optOut => optOut.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class EmailCustomTemplateConfiguration : IEntityTypeConfiguration<EmailCustomTemplateEntity>
{
    public void Configure(EntityTypeBuilder<EmailCustomTemplateEntity> builder)
    {
        builder.ToTable("EmailCustomTemplates");
        builder.HasKey(template => template.Id);
        builder.Property(template => template.Id).ValueGeneratedNever();
        builder.Property(template => template.Name).HasMaxLength(EmailCustomTemplateEntity.MaxNameLength).IsRequired();
        builder.HasIndex(template => new { template.TenantId, template.Name });
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(template => template.TenantId).OnDelete(DeleteBehavior.Cascade);
    }
}
