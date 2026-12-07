using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentOntologyFunctionConfiguration : IEntityTypeConfiguration<AgentOntologyFunctionEntity>
{
    public const int FunctionApiNameMaxLength = 64;

    public void Configure(EntityTypeBuilder<AgentOntologyFunctionEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentOntologyFunctions);
        builder.HasKey(function => function.Id);
        builder.Property(function => function.Id).ValueGeneratedNever();
        builder.Property(function => function.TenantId).IsRequired();
        builder.Property(function => function.AgentId).IsRequired();
        builder.Property(function => function.FunctionApiName).HasMaxLength(FunctionApiNameMaxLength).IsRequired();
        builder.Property(function => function.CreatedAt).IsRequired();
        builder.HasIndex(function => new { function.TenantId, function.AgentId, function.FunctionApiName }).IsUnique();
        builder.HasOne(function => function.Agent)
            .WithMany(agent => agent.OntologyFunctions)
            .HasForeignKey(function => new { function.TenantId, function.AgentId })
            .HasPrincipalKey(agent => new { agent.TenantId, agent.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
