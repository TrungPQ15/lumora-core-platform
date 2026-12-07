using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentEvaluationSuiteConfiguration : IEntityTypeConfiguration<AgentEvaluationSuiteEntity>
{
    public void Configure(EntityTypeBuilder<AgentEvaluationSuiteEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentEvaluationSuites);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Name).HasMaxLength(200).IsRequired();
        builder.Property(item => item.Description).HasMaxLength(1000);
        builder.HasIndex(item => new { item.TenantId, item.AgentId });
        builder.Property(item => item.ScheduleCron).HasMaxLength(100);
        builder.Property(item => item.ScheduleModelIds).HasColumnType("uuid[]").IsRequired();
        builder.Property(item => item.PassScore).HasPrecision(3, 2).HasDefaultValue(0.7m);
        builder.HasIndex(item => item.ScheduleCron).HasFilter("\"ScheduleCron\" IS NOT NULL");
        builder.HasOne<AgentEntity>().WithMany().HasForeignKey(item => item.AgentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(item => item.Cases).WithOne().HasForeignKey(item => item.SuiteId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AgentEvaluationCaseConfiguration : IEntityTypeConfiguration<AgentEvaluationCaseEntity>
{
    public void Configure(EntityTypeBuilder<AgentEvaluationCaseEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentEvaluationCases);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Question).HasMaxLength(4000).IsRequired();
        builder.Property(item => item.ExpectedFunctions).HasColumnType("text[]").IsRequired();
        builder.Property(item => item.ExpectedPhrases).HasColumnType("text[]").IsRequired();
        builder.Property(item => item.Rubric).HasMaxLength(2000);
        builder.Property(item => item.Inputs).HasColumnType("jsonb");
        builder.HasIndex(item => new { item.SuiteId, item.SortOrder });
    }
}

public sealed class AgentEvaluationRunConfiguration : IEntityTypeConfiguration<AgentEvaluationRunEntity>
{
    public void Configure(EntityTypeBuilder<AgentEvaluationRunEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentEvaluationRuns);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.ModelDeploymentIds).HasColumnType("uuid[]").IsRequired();
        builder.Property(item => item.CaseIds).HasColumnType("uuid[]").IsRequired().HasDefaultValueSql("'{}'::uuid[]");
        builder.Property(item => item.PolicyVersion).HasMaxLength(64).IsRequired();
        builder.Property(item => item.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(item => item.AverageScore).HasPrecision(5, 4);
        builder.Property(item => item.LeaseOwner).HasMaxLength(100);
        builder.Property(item => item.ErrorCode).HasMaxLength(64);
        builder.HasIndex(item => new { item.TenantId, item.SuiteId, item.CreatedAt });
        builder.HasIndex(item => new { item.Status, item.CreatedAt });
        builder.HasOne<AgentEvaluationSuiteEntity>().WithMany().HasForeignKey(item => item.SuiteId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(item => item.Results).WithOne().HasForeignKey(item => item.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AgentEvaluationResultConfiguration : IEntityTypeConfiguration<AgentEvaluationResultEntity>
{
    public void Configure(EntityTypeBuilder<AgentEvaluationResultEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentEvaluationResults);
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Score).HasPrecision(5, 4);
        builder.Property(item => item.Answer).HasMaxLength(20000).IsRequired();
        builder.Property(item => item.FunctionsCalled).HasColumnType("text[]").IsRequired();
        builder.Property(item => item.Checks).HasColumnType("jsonb").IsRequired();
        builder.Property(item => item.GraderReason).HasMaxLength(1000);
        builder.Property(item => item.ErrorCode).HasMaxLength(64);
        builder.HasIndex(item => new { item.RunId, item.CaseId, item.ModelDeploymentId }).IsUnique();
        builder.HasOne<AgentEvaluationCaseEntity>().WithMany().HasForeignKey(item => item.CaseId).OnDelete(DeleteBehavior.Cascade);
    }
}
