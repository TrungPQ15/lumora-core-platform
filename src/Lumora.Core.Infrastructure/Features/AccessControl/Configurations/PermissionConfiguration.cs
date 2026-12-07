using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Infrastructure.Configurations;

public class PermissionConfiguration : IEntityTypeConfiguration<PermissionEntity>
{

    public void Configure(EntityTypeBuilder<PermissionEntity> builder)
    {
        builder.ToTable(AccessControlTableNames.Permissions);
        builder.HasKey(p => p.Id);
        builder.Property(x => x.Id).ValueGeneratedOnAdd();
        builder.Property(p => p.Code).HasMaxLength(100).IsRequired();
        builder.HasIndex(p => p.Code).IsUnique();
        builder.Property(p => p.Scope).HasConversion<string>().HasMaxLength(16).IsRequired();

        builder.HasData(CoreSeed());
    }

    /// <summary>Every Core permission row with its scope (new instances on each call).</summary>
    public static PermissionEntity[] CoreSeed()
    {
        var rows = new[]
        {
          new PermissionEntity { Id = 12, Code = Permissions.User.View, Type = Permissions.User.Type },
          new PermissionEntity { Id = 13, Code = Permissions.User.Manage, Type = Permissions.User.Type },
          new PermissionEntity { Id = 14, Code = Permissions.Role.View, Type = Permissions.Role.Type },
          new PermissionEntity { Id = 15, Code = Permissions.Role.Create, Type = Permissions.Role.Type },
          new PermissionEntity { Id = 16, Code = Permissions.Role.Update, Type = Permissions.Role.Type },
          new PermissionEntity { Id = 17, Code = Permissions.Role.Delete, Type = Permissions.Role.Type },
          new PermissionEntity { Id = 18, Code = Permissions.Role.Assign, Type = Permissions.Role.Type },
          new PermissionEntity { Id = 19, Code = Permissions.Agent.View, Type = Permissions.Agent.Type },
          new PermissionEntity { Id = 20, Code = Permissions.Agent.Create, Type = Permissions.Agent.Type },
          new PermissionEntity { Id = 21, Code = Permissions.Agent.Update, Type = Permissions.Agent.Type },
          new PermissionEntity { Id = 22, Code = Permissions.Agent.Publish, Type = Permissions.Agent.Type },
          new PermissionEntity { Id = 23, Code = Permissions.Agent.Archive, Type = Permissions.Agent.Type },
          new PermissionEntity { Id = 25, Code = Permissions.Agent.Provision, Type = Permissions.Agent.Type },
          new PermissionEntity { Id = 26, Code = Permissions.Agent.Delete, Type = Permissions.Agent.Type },
          new PermissionEntity { Id = 27, Code = Permissions.Agent.ManageTools, Type = Permissions.Agent.Type },
          new PermissionEntity { Id = 28, Code = Permissions.Agent.ManageModels, Type = Permissions.Agent.Type },
          new PermissionEntity { Id = 29, Code = Permissions.Agent.ManageKnowledge, Type = Permissions.Agent.Type },
          new PermissionEntity { Id = 30, Code = Permissions.Agent.Chat, Type = Permissions.Agent.Type },
          new PermissionEntity { Id = 31, Code = Permissions.AiModel.View, Type = Permissions.AiModel.Type },
          new PermissionEntity { Id = 32, Code = Permissions.AiModel.Create, Type = Permissions.AiModel.Type },
          new PermissionEntity { Id = 33, Code = Permissions.AiModel.Update, Type = Permissions.AiModel.Type },
          new PermissionEntity { Id = 34, Code = Permissions.AiModel.Enable, Type = Permissions.AiModel.Type },
          new PermissionEntity { Id = 35, Code = Permissions.AiModel.Disable, Type = Permissions.AiModel.Type },
          new PermissionEntity { Id = 36, Code = Permissions.AiModel.Manage, Type = Permissions.AiModel.Type },
          new PermissionEntity { Id = 37, Code = Permissions.Tenant.View, Type = Permissions.Tenant.Type },
          new PermissionEntity { Id = 38, Code = Permissions.Tenant.Create, Type = Permissions.Tenant.Type },
          new PermissionEntity { Id = 39, Code = Permissions.Tenant.Update, Type = Permissions.Tenant.Type },
          new PermissionEntity { Id = 40, Code = Permissions.Tenant.Delete, Type = Permissions.Tenant.Type },
          new PermissionEntity { Id = 41, Code = Permissions.Tenant.Manage, Type = Permissions.Tenant.Type },
          new PermissionEntity { Id = 42, Code = Permissions.Tenant.Resolve, Type = Permissions.Tenant.Type },
          new PermissionEntity { Id = 43, Code = Permissions.Tenant.ManageDomains, Type = Permissions.Tenant.Type },
          new PermissionEntity { Id = 44, Code = Permissions.Tenant.ManageMembers, Type = Permissions.Tenant.Type },
          new PermissionEntity { Id = 45, Code = Permissions.Audit.View, Type = Permissions.Audit.Type },
          new PermissionEntity { Id = 46, Code = Permissions.Audit.Export, Type = Permissions.Audit.Type },
          new PermissionEntity { Id = 47, Code = Permissions.Audit.Manage, Type = Permissions.Audit.Type },
          new PermissionEntity { Id = 55, Code = Permissions.Billing.View, Type = Permissions.Billing.Type },
          new PermissionEntity { Id = 56, Code = Permissions.Billing.Manage, Type = Permissions.Billing.Type },
          new PermissionEntity { Id = 57, Code = Permissions.Billing.CreateSubscription, Type = Permissions.Billing.Type },
          new PermissionEntity { Id = 58, Code = Permissions.Billing.UpdateSubscription, Type = Permissions.Billing.Type },
          new PermissionEntity { Id = 59, Code = Permissions.Billing.CancelSubscription, Type = Permissions.Billing.Type },
          new PermissionEntity { Id = 60, Code = Permissions.Billing.ViewPayments, Type = Permissions.Billing.Type },
          new PermissionEntity { Id = 61, Code = Permissions.Billing.ManagePayments, Type = Permissions.Billing.Type },
          new PermissionEntity { Id = 62, Code = Permissions.Overview.View, Type = Permissions.Overview.Type },
          new PermissionEntity { Id = 63, Code = Permissions.Notifications.View, Type = Permissions.Notifications.Type },
          new PermissionEntity { Id = 64, Code = Permissions.Settings.View, Type = Permissions.Settings.Type },
          new PermissionEntity { Id = 65, Code = Permissions.Settings.Update, Type = Permissions.Settings.Type },
          new PermissionEntity { Id = 66, Code = Permissions.User.Activate, Type = Permissions.User.Type },
          new PermissionEntity { Id = 67, Code = Permissions.User.Deactivate, Type = Permissions.User.Type },
          new PermissionEntity { Id = 68, Code = Permissions.User.Delete, Type = Permissions.User.Type },
          new PermissionEntity { Id = 69, Code = Permissions.AiModel.Delete, Type = Permissions.AiModel.Type },
          new PermissionEntity { Id = 70, Code = Permissions.Tenant.Activate, Type = Permissions.Tenant.Type },
          new PermissionEntity { Id = 71, Code = Permissions.Tenant.Deactivate, Type = Permissions.Tenant.Type },
          new PermissionEntity { Id = 72, Code = Permissions.Agent.Restore, Type = Permissions.Agent.Type },
          new PermissionEntity { Id = 73, Code = Permissions.Role.Activate, Type = Permissions.Role.Type },
          new PermissionEntity { Id = 74, Code = Permissions.Role.Deactivate, Type = Permissions.Role.Type },
          new PermissionEntity { Id = 76, Code = Permissions.Agent.ManageMapping, Type = Permissions.Agent.Type },
          new PermissionEntity { Id = 79, Code = Permissions.Ontology.View, Type = Permissions.Ontology.Type },
          new PermissionEntity { Id = 80, Code = Permissions.HelpCenter.View, Type = Permissions.HelpCenter.Type },
          new PermissionEntity { Id = 81, Code = Permissions.HelpCenter.Manage, Type = Permissions.HelpCenter.Type },
          new PermissionEntity { Id = 82, Code = Permissions.Department.View, Type = Permissions.Department.Type },
          new PermissionEntity { Id = 83, Code = Permissions.Department.Manage, Type = Permissions.Department.Type },
          new PermissionEntity { Id = 84, Code = Permissions.EmailTemplate.View, Type = Permissions.EmailTemplate.Type },
          new PermissionEntity { Id = 85, Code = Permissions.EmailTemplate.Manage, Type = Permissions.EmailTemplate.Type },
          new PermissionEntity { Id = 86, Code = Permissions.EmailTemplate.ManageDefaults, Type = Permissions.EmailTemplate.Type },
          new PermissionEntity { Id = 87, Code = Permissions.Legal.Manage, Type = Permissions.Legal.Type },
          new PermissionEntity { Id = 88, Code = Permissions.Navigation.Manage, Type = Permissions.Navigation.Type },
          // Phase 15: replace CAN_CREATE_WORKSPACE (77) and CAN_MANAGE_WORKSPACE (78); ids are never reused.
          new PermissionEntity { Id = 89, Code = Permissions.Ontology.Create, Type = Permissions.Ontology.Type },
          new PermissionEntity { Id = 90, Code = Permissions.Ontology.Manage, Type = Permissions.Ontology.Type },
          new PermissionEntity { Id = 91, Code = Permissions.Billing.GrantSubscription, Type = Permissions.Billing.Type },
          new PermissionEntity { Id = 92, Code = Permissions.Jobs.Manage, Type = Permissions.Jobs.Type },
          // Phase 22: the platform's plugin catalog.
          new PermissionEntity { Id = 93, Code = Permissions.AgentPlugins.ManageCatalog, Type = Permissions.AgentPlugins.Type },
          // Roles per tenant (2026-11-26): platform roles and the built-in tenant roles.
          new PermissionEntity { Id = 94, Code = Permissions.Role.ManagePlatformRoles, Type = Permissions.Role.Type },
          // The tenant's retention periods (2026-11-27); Owner and Admin by default.
          new PermissionEntity { Id = 95, Code = Permissions.Settings.ManageRetention, Type = Permissions.Settings.Type },
          // Email campaigns (2026-11-28); Owner and Admin by default.
          new PermissionEntity { Id = 96, Code = Permissions.EmailCampaign.View, Type = Permissions.EmailCampaign.Type },
          new PermissionEntity { Id = 97, Code = Permissions.EmailCampaign.Send, Type = Permissions.EmailCampaign.Type },
          // AI translation (2026-11-28); Owner and Admin by default.
          new PermissionEntity { Id = 98, Code = Permissions.Translation.Use, Type = Permissions.Translation.Type },
          // Messaging channels and the customer inbox (2026-12-07); Owner and Admin by default.
          new PermissionEntity { Id = 99, Code = Permissions.Agent.ManageChannels, Type = Permissions.Agent.Type },
          new PermissionEntity { Id = 100, Code = Permissions.Inbox.Use, Type = Permissions.Inbox.Type }
        };
        foreach (var row in rows) row.Scope = Permissions.ScopeOf(row.Code);
        return rows;
    }
}
