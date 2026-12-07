using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;

namespace Lumora.Core.Infrastructure.Configurations;

public class AgentConfiguration : IEntityTypeConfiguration<AgentEntity>
{
    public void Configure(EntityTypeBuilder<AgentEntity> builder)
    {
        builder.ToTable(AgentTableNames.Agents);

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .ValueGeneratedNever();

        builder.Property(x => x.TenantId).IsRequired();
        builder.HasAlternateKey(x => new { x.TenantId, x.Id });

        builder.Property(x => x.Name)
            .HasMaxLength(120)
            .IsRequired();

        builder.Property(x => x.Description)
            .HasMaxLength(1000);

        builder.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.Property(x => x.Instructions)
            .HasColumnType("text")
            .HasMaxLength(20000);

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(x => x.Visibility)
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();

        builder.Property(x => x.IsPublished)
            .IsRequired();

        builder.Property(x => x.Metadata)
            .HasColumnType("jsonb");
        builder.Property(x => x.SessionSetup)
            .HasColumnType("jsonb");

        builder.Property(x => x.CreatedAt)
            .IsRequired();

        builder.Property(x => x.UpdatedAt);

        builder.HasIndex(x => new { x.TenantId, x.Name });
        builder.HasIndex(x => new { x.TenantId, x.Status });
        builder.HasIndex(x => new { x.TenantId, x.IsPublished });
        builder.HasIndex(x => new { x.TenantId, x.Visibility });
        builder.HasIndex(x => x.CreatedByUserId);
        builder.HasIndex(x => new { x.TenantId, x.CreatedAt });

        builder.HasMany(x => x.KnowledgeFiles)
            .WithOne(x => x.Agent)
            .HasForeignKey(x => new { x.TenantId, x.AgentId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.IngestionJobs)
            .WithOne(x => x.Agent)
            .HasForeignKey(x => new { x.TenantId, x.AgentId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);

        // Columns from before Phase 25 (see AgentEntity), with their constraints unchanged until they are dropped.
        builder.Property(x => x.LegacyOntologyPackId).HasColumnName("OntologyPackId");
        builder.Property(x => x.LegacyOntologyPackVersionId).HasColumnName("OntologyPackVersionId");
        builder.Property(x => x.LegacyOntologyActionTypes).HasColumnName("OntologyActionTypes").HasColumnType("text[]");
        builder.Property(x => x.LegacyOntologyExtraPackIds).HasColumnName("OntologyExtraPackIds").HasColumnType("uuid[]")
            .IsRequired();
        builder.HasOne<OntologyPackEntity>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.LegacyOntologyPackId })
            .HasPrincipalKey(pack => new { pack.TenantId, pack.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<OntologyPackVersionEntity>()
            .WithMany()
            .HasForeignKey(x => new { x.TenantId, x.LegacyOntologyPackVersionId })
            .HasPrincipalKey(version => new { version.TenantId, version.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.TenantId, x.LegacyOntologyPackId });

        builder.HasMany(x => x.DeploymentModels)
            .WithOne(x => x.Agent)
            .HasForeignKey(x => new { x.TenantId, x.AgentId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.ProviderBindings)
            .WithOne(x => x.Agent)
            .HasForeignKey(x => new { x.TenantId, x.AgentId })
            .HasPrincipalKey(x => new { x.TenantId, x.Id })
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<UserEntity>()
            .WithMany(x => x.Agents)
            .HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}