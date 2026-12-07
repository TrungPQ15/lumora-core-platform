using Lumora.Core.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Features.DataLifecycle;

public sealed class RetentionSettingConfiguration : IEntityTypeConfiguration<RetentionSettingEntity>
{
    public void Configure(EntityTypeBuilder<RetentionSettingEntity> builder)
    {
        builder.ToTable("RetentionSettings");
        builder.HasKey(setting => setting.Id);
        builder.Property(setting => setting.Kind).HasMaxLength(RetentionSettingEntity.MaxKindLength).IsRequired();
        // One row per tenant and kind; platform kinds (no tenant) once each.
        builder.HasIndex(setting => new { setting.TenantId, setting.Kind }).IsUnique().AreNullsDistinct(false);
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(setting => setting.TenantId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(setting => setting.UpdatedByUserId).OnDelete(DeleteBehavior.SetNull);
    }
}

public sealed class DataPurgeRequestConfiguration : IEntityTypeConfiguration<DataPurgeRequestEntity>
{
    public void Configure(EntityTypeBuilder<DataPurgeRequestEntity> builder)
    {
        builder.ToTable("DataPurgeRequests");
        builder.HasKey(request => request.Id);
        builder.Property(request => request.Kind).HasMaxLength(RetentionSettingEntity.MaxKindLength).IsRequired();
        builder.Property(request => request.TargetName).HasMaxLength(DataPurgeRequestEntity.MaxNameLength).IsRequired();
        builder.Property(request => request.Reason).HasConversion<string>().HasMaxLength(16);
        builder.Property(request => request.Status).HasConversion<string>().HasMaxLength(16);
        builder.Property(request => request.LeaseOwner).HasMaxLength(200);
        builder.Property(request => request.Error).HasMaxLength(DataPurgeRequestEntity.MaxErrorLength);
        builder.HasIndex(request => new { request.Status, request.RequestedAt });
        builder.HasIndex(request => new { request.Kind, request.TargetId });
        builder.HasIndex(request => new { request.TenantId, request.RequestedAt });
        // The record of a deletion outlives what it deleted: no foreign keys.
    }
}
