using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Lumora.Core.Infrastructure.Configurations;

public sealed class AgentConnectorConfiguration : IEntityTypeConfiguration<AgentConnectorEntity>
{
    public void Configure(EntityTypeBuilder<AgentConnectorEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentConnectors);
        builder.HasKey(connector => connector.Id);
        builder.Property(connector => connector.Id).ValueGeneratedNever();
        builder.Property(connector => connector.Name).HasMaxLength(AgentConnectorLimits.MaxNameLength).IsRequired();
        builder.Property(connector => connector.Label).HasMaxLength(AgentConnectorLimits.MaxLabelLength).IsRequired();
        builder.Property(connector => connector.ServerUrl).HasMaxLength(AgentConnectorLimits.MaxUrlLength).IsRequired();
        builder.Property(connector => connector.Description).HasMaxLength(AgentConnectorLimits.MaxDescriptionLength).IsRequired();
        // Data Protection output is longer than the token itself.
        builder.Property(connector => connector.ProtectedToken).HasMaxLength(AgentConnectorLimits.MaxTokenLength * 3);
        builder.Property(connector => connector.AllowedTools).IsRequired();
        builder.Property(connector => connector.ApprovalMode).HasConversion<string>().HasMaxLength(16).IsRequired()
            .HasDefaultValue(AgentConnectorApprovalMode.Assisted).HasSentinel((AgentConnectorApprovalMode)(-1));
        builder.Property(connector => connector.Publisher).HasMaxLength(100).IsRequired().HasDefaultValue("");
        builder.Property(connector => connector.Category).HasMaxLength(40).IsRequired().HasDefaultValue("");
        builder.Property(connector => connector.IconUrl).HasMaxLength(AgentConnectorLimits.MaxUrlLength);
        builder.Property(connector => connector.Skills).HasColumnType("jsonb");
        builder.Property(connector => connector.AuthMode).HasConversion<string>().HasMaxLength(16).IsRequired()
            .HasDefaultValue(AgentConnectorAuthMode.Shared).HasSentinel((AgentConnectorAuthMode)(-1));
        builder.Property(connector => connector.OAuthClientId).HasMaxLength(500);
        builder.Property(connector => connector.OAuthAppName).HasMaxLength(40);
        builder.Property(connector => connector.ProtectedOAuthClientSecret).HasMaxLength(4000);
        builder.Property(connector => connector.OAuthAuthorizationEndpoint).HasMaxLength(1000);
        builder.Property(connector => connector.OAuthTokenEndpoint).HasMaxLength(1000);
        builder.Property(connector => connector.OAuthScopes).HasMaxLength(1000);
        builder.HasIndex(connector => new { connector.TenantId, connector.Label }).IsUnique();
        builder.HasOne<TenantEntity>().WithMany().HasForeignKey(connector => connector.TenantId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(connector => connector.CreatedByUserId).OnDelete(DeleteBehavior.SetNull);
    }
}

public sealed class AgentConnectorToolGrantConfiguration : IEntityTypeConfiguration<AgentConnectorToolGrantEntity>
{
    public void Configure(EntityTypeBuilder<AgentConnectorToolGrantEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentConnectorToolGrants);
        builder.HasKey(grant => grant.Id);
        builder.Property(grant => grant.Id).ValueGeneratedNever();
        builder.Property(grant => grant.ToolName).HasMaxLength(AgentConnectorLimits.MaxToolNameLength).IsRequired();
        builder.HasIndex(grant => new { grant.UserId, grant.ConnectorId, grant.ToolName }).IsUnique();
        builder.HasIndex(grant => new { grant.TenantId, grant.UserId });
        // Removing the connector or the account removes the grants.
        builder.HasOne<AgentConnectorEntity>().WithMany().HasForeignKey(grant => grant.ConnectorId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(grant => grant.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AgentConnectorUserTokenConfiguration : IEntityTypeConfiguration<AgentConnectorUserTokenEntity>
{
    public void Configure(EntityTypeBuilder<AgentConnectorUserTokenEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentConnectorUserTokens);
        builder.HasKey(token => token.Id);
        builder.Property(token => token.Id).ValueGeneratedNever();
        builder.Property(token => token.ProtectedAccessToken).IsRequired();
        builder.HasIndex(token => new { token.UserId, token.ConnectorId }).IsUnique();
        builder.HasIndex(token => new { token.TenantId, token.UserId });
        builder.HasOne<AgentConnectorEntity>().WithMany().HasForeignKey(token => token.ConnectorId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(token => token.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AgentPersonPluginConfiguration : IEntityTypeConfiguration<AgentPersonPluginEntity>
{
    public void Configure(EntityTypeBuilder<AgentPersonPluginEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentPersonPlugins);
        builder.HasKey(choice => choice.Id);
        builder.Property(choice => choice.Id).ValueGeneratedNever();
        builder.HasIndex(choice => new { choice.UserId, choice.ConnectorId }).IsUnique();
        builder.HasIndex(choice => new { choice.TenantId, choice.UserId });
        // Removing the connector or the account removes the choice.
        builder.HasOne<AgentConnectorEntity>().WithMany().HasForeignKey(choice => choice.ConnectorId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(choice => choice.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AgentSkillFileConfiguration : IEntityTypeConfiguration<AgentSkillFileEntity>
{
    public void Configure(EntityTypeBuilder<AgentSkillFileEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentSkillFiles);
        builder.HasKey(file => file.Id);
        builder.Property(file => file.Id).ValueGeneratedNever();
        builder.Property(file => file.SkillName).HasMaxLength(40).IsRequired();
        builder.Property(file => file.Path).HasMaxLength(300).IsRequired();
        builder.Property(file => file.Content).IsRequired();
        builder.HasIndex(file => new { file.ConnectorId, file.SkillName, file.Path }).IsUnique();
        builder.HasIndex(file => file.TenantId);
        builder.HasOne<AgentConnectorEntity>().WithMany().HasForeignKey(file => file.ConnectorId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class AgentMemoryConfiguration : IEntityTypeConfiguration<AgentMemoryEntity>
{
    public void Configure(EntityTypeBuilder<AgentMemoryEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentMemories);
        builder.HasKey(memory => memory.Id);
        builder.Property(memory => memory.Id).ValueGeneratedNever();
        builder.Property(memory => memory.Content).HasMaxLength(AgentMemoryLimits.MaxContentLength).IsRequired();
        builder.HasIndex(memory => new { memory.TenantId, memory.UserId, memory.AgentId, memory.CreatedAt });
        builder.HasOne<AgentEntity>().WithMany()
            .HasForeignKey(memory => new { memory.TenantId, memory.AgentId })
            .HasPrincipalKey(agent => new { agent.TenantId, agent.Id })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<UserEntity>().WithMany().HasForeignKey(memory => memory.UserId).OnDelete(DeleteBehavior.Cascade);
        // A deleted conversation keeps what was remembered in it.
        builder.HasOne<AgentChatSessionEntity>().WithMany().HasForeignKey(memory => memory.SessionId).OnDelete(DeleteBehavior.SetNull);
    }
}

// Phase 22: the platform's plugin catalog, seeded with the entries checked on 2026-11-22 and 2026-11-23 (fixed IDs).
public sealed class AgentPluginCatalogConfiguration : IEntityTypeConfiguration<AgentPluginCatalogEntryEntity>
{
    public void Configure(EntityTypeBuilder<AgentPluginCatalogEntryEntity> builder)
    {
        builder.ToTable(AgentTableNames.AgentPluginCatalog);
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Id).ValueGeneratedNever();
        builder.Property(entry => entry.Key).HasMaxLength(AgentConnectorLimits.MaxLabelLength).IsRequired();
        builder.Property(entry => entry.Name).HasMaxLength(AgentConnectorLimits.MaxNameLength).IsRequired();
        builder.Property(entry => entry.Publisher).HasMaxLength(100).IsRequired();
        builder.Property(entry => entry.Category).HasMaxLength(40).IsRequired();
        builder.Property(entry => entry.ServerUrl).HasMaxLength(AgentConnectorLimits.MaxUrlLength).IsRequired();
        builder.Property(entry => entry.Description).HasMaxLength(AgentConnectorLimits.MaxDescriptionLength).IsRequired();
        builder.Property(entry => entry.AuthMode).HasConversion<string>().HasMaxLength(16).IsRequired()
            .HasDefaultValue(AgentConnectorAuthMode.Shared).HasSentinel((AgentConnectorAuthMode)(-1));
        builder.Property(entry => entry.Scopes).HasMaxLength(1000);
        builder.Property(entry => entry.AppName).HasMaxLength(40);
        builder.Property(entry => entry.IconUrl).HasMaxLength(AgentConnectorLimits.MaxUrlLength);
        builder.HasIndex(entry => entry.Key).IsUnique();
        builder.HasData(Lumora.Core.Application.Features.Agents.Plugins.AgentPluginCatalog.Entries.Select((entry, index) =>
            new AgentPluginCatalogEntryEntity
            {
                Id = Lumora.Core.Application.Features.Agents.Plugins.AgentPluginCatalog.SeedId(index),
                Key = entry.Key,
                Name = entry.Name,
                Publisher = entry.Publisher,
                Category = entry.Category,
                ServerUrl = entry.ServerUrl,
                Description = entry.Description,
                AuthMode = entry.AuthMode,
                Scopes = entry.Scopes,
                AppName = entry.AppName,
                IconUrl = entry.IconUrl,
                IsEnabled = true,
                CreatedAt = Lumora.Core.Application.Features.Agents.Plugins.AgentPluginCatalog.SeededAt,
                UpdatedAt = Lumora.Core.Application.Features.Agents.Plugins.AgentPluginCatalog.SeededAt
            }));
    }
}
