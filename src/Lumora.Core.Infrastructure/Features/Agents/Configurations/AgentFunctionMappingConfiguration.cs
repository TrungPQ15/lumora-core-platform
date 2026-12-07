using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentFunctionMappingConfiguration : IEntityTypeConfiguration<AgentFunctionMappingEntity>
{
    public void Configure(EntityTypeBuilder<AgentFunctionMappingEntity> builder)
    {
        builder.ToTable(AgentFunctionTableNames.AgentFunctionMappings);
        builder.HasKey(mapping => mapping.Id);
        builder.Property(mapping => mapping.Id).ValueGeneratedNever();
        builder.Property(mapping => mapping.FunctionKey).HasMaxLength(64).IsRequired();
        builder.Property(mapping => mapping.Version).IsRowVersion();
        builder.HasIndex(mapping => new { mapping.TenantId, mapping.FunctionKey }).IsUnique();
        builder.HasIndex(mapping => mapping.AgentId);
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(mapping => mapping.TenantId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AgentEntity>().WithMany().HasForeignKey(mapping => mapping.AgentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AiModelDeploymentEntity>().WithMany().HasForeignKey(mapping => mapping.ModelDeploymentId)
            .OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(mapping => mapping.UpdatedByUserId).OnDelete(DeleteBehavior.SetNull);
    }
}
