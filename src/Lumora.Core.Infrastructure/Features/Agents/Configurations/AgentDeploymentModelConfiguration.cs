using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;

namespace Lumora.Core.Infrastructure.Configurations;

public class AgentDeploymentModelConfiguration : IEntityTypeConfiguration<AgentDeploymentModelEntity>
{
    public void Configure(EntityTypeBuilder<AgentDeploymentModelEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentDeploymentModels);

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .ValueGeneratedNever();

        builder.Property(x => x.AgentId)
            .IsRequired();

        builder.Property(x => x.TenantId)
            .IsRequired();

        builder.Property(x => x.AiModelDeploymentId)
            .IsRequired();

        builder.Property(x => x.IsDefault)
            .IsRequired();

        builder.Property(x => x.Temperature);

        builder.Property(x => x.MaxTokens);

        builder.Property(x => x.IsEnabled).IsRequired();
        builder.Property(x => x.CreatedAt).IsRequired();
        builder.Property(x => x.UpdatedAt).IsRequired();
        builder.Property(x => x.Metadata).HasColumnType("jsonb");

        builder.HasIndex(x => x.AgentId);
        builder.HasIndex(x => new { x.TenantId, x.AgentId });
        builder.HasIndex(x => x.AiModelDeploymentId);
        builder.HasIndex(x => new { x.TenantId, x.AgentId, x.IsDefault });
        builder.HasIndex(x => new { x.TenantId, x.AgentId })
            .IsUnique()
            .HasFilter("\"IsDefault\" = TRUE");

        builder.HasOne(x => x.Agent)
            .WithMany(x => x.DeploymentModels)
            .HasForeignKey(x => new { x.TenantId, x.AgentId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.AiModelDeployment)
            .WithMany(x => x.AgentDeploymentModels)
            .HasForeignKey(x => x.AiModelDeploymentId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}