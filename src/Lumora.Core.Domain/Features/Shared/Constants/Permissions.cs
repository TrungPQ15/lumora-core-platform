namespace Lumora.Core.Domain.Constants;

/// <summary>
/// Lumora Core permission codes. Products define their own codes in their own class (for example
/// <c>LanguagePermissions</c>) and register them with <c>AddLumoraPermissionPolicies</c> and
/// <c>HasPermissionSeed</c>.
/// </summary>
public static class Permissions
{
    /// <summary>
    /// Core permissions that are about no single tenant (roles per tenant, 2026-11-26): only platform roles hold them.
    /// Every other Core permission is a tenant permission. Products give the scope in <c>ProductPermissionSeed</c>.
    /// </summary>
    public static readonly IReadOnlySet<string> PlatformCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        User.Delete, Role.ManagePlatformRoles,
        AiModel.View, AiModel.Create, AiModel.Update, AiModel.Enable, AiModel.Disable, AiModel.Manage, AiModel.Delete,
        Tenant.View, Tenant.Create, Tenant.Update, Tenant.Delete, Tenant.Manage, Tenant.Activate, Tenant.Deactivate,
        Tenant.Resolve, Tenant.ManageDomains, Tenant.ManageMembers,
        Billing.Manage, Billing.ManagePayments, Billing.GrantSubscription,
        EmailTemplate.ManageDefaults, Legal.Manage, Jobs.Manage, AgentPlugins.ManageCatalog
    };

    public static Enums.PermissionScope ScopeOf(string code) =>
        PlatformCodes.Contains(code) ? Enums.PermissionScope.Platform : Enums.PermissionScope.Tenant;

    public static class Overview
    {
        public const string Type = nameof(Overview);
        public const string View = "CAN_VIEW_OVERVIEW";
    }

    public static class Notifications
    {
        public const string Type = nameof(Notifications);
        public const string View = "CAN_VIEW_NOTIFICATIONS";
    }

    public static class Settings
    {
        public const string Type = nameof(Settings);
        public const string View = "CAN_VIEW_SETTINGS";
        public const string Update = "CAN_UPDATE_SETTINGS";
        // Set how long the tenant keeps deleted things, and see its permanent deletions (Settings → Retention).
        // CAN_UPDATE_SETTINGS is every member's own settings and never covers the tenant's data (2026-11-27).
        public const string ManageRetention = "CAN_MANAGE_RETENTION";
    }

    public static class User
    {
        public const string Type = nameof(User);
        public const string View = "CAN_VIEW_USER";
        public const string Manage = "CAN_MANAGE_USER";
        public const string Activate = "CAN_ACTIVATE_USER";
        public const string Deactivate = "CAN_DEACTIVATE_USER";
        public const string Delete = "CAN_DELETE_USER";
    }

    public static class Role
    {
        public const string Type = nameof(Role);
        public const string View = "CAN_VIEW_ROLE";
        public const string Create = "CAN_CREATE_ROLE";
        public const string Update = "CAN_UPDATE_ROLE";
        public const string Delete = "CAN_DELETE_ROLE";
        public const string Assign = "CAN_ASSIGN_ROLE";
        public const string Activate = "CAN_ACTIVATE_ROLE";
        public const string Deactivate = "CAN_DEACTIVATE_ROLE";
        // Give and take platform roles, and change the built-in tenant roles every tenant shares (platform-wide).
        public const string ManagePlatformRoles = "CAN_MANAGE_PLATFORM_ROLES";
    }

    public static class Agent
    {
        public const string Type = nameof(Agent);
        public const string View = "CAN_VIEW_AGENT";
        public const string Create = "CAN_CREATE_AGENT";
        public const string Update = "CAN_UPDATE_AGENT";
        public const string Delete = "CAN_DELETE_AGENT";
        public const string Provision = "CAN_PROVISION_AGENT";
        public const string Publish = "CAN_PUBLISH_AGENT";
        public const string Archive = "CAN_ARCHIVE_AGENT";
        public const string Restore = "CAN_RESTORE_AGENT";
        public const string ManageTools = "CAN_MANAGE_AGENT_TOOLS";
        public const string ManageModels = "CAN_MANAGE_AGENT_MODELS";
        public const string ManageKnowledge = "CAN_MANAGE_AGENT_KNOWLEDGE";
        public const string Chat = "CAN_CHAT_WITH_AGENT";
        public const string ManageMapping = "CAN_MANAGE_AGENT_MAPPING";
        // Connect an agent to Telegram or Messenger (2026-12-07); Owner and Admin by default.
        public const string ManageChannels = "CAN_MANAGE_AGENT_CHANNELS";
    }

    public static class Ontology
    {
        public const string Type = nameof(Ontology);
        public const string View = "CAN_VIEW_ONTOLOGY";
        // Create or import an ontology (the creator owns it).
        public const string Create = "CAN_CREATE_ONTOLOGY";
        // Every permission on every ontology of the tenant (the administrator override).
        public const string Manage = "CAN_MANAGE_ONTOLOGY";
    }

    public static class AiModel
    {
        public const string Type = nameof(AiModel);
        public const string View = "CAN_VIEW_AI_MODEL";
        public const string Create = "CAN_CREATE_AI_MODEL";
        public const string Update = "CAN_UPDATE_AI_MODEL";
        public const string Enable = "CAN_ENABLE_AI_MODEL";
        public const string Disable = "CAN_DISABLE_AI_MODEL";
        public const string Manage = "CAN_MANAGE_AI_MODEL";
        public const string Delete = "CAN_DELETE_AI_MODEL";
    }

    public static class Tenant
    {
        public const string Type = nameof(Tenant);
        public const string View = "CAN_VIEW_TENANT";
        public const string Create = "CAN_CREATE_TENANT";
        public const string Update = "CAN_UPDATE_TENANT";
        public const string Delete = "CAN_DELETE_TENANT";
        public const string Manage = "CAN_MANAGE_TENANT";
        public const string Activate = "CAN_ACTIVATE_TENANT";
        public const string Deactivate = "CAN_DEACTIVATE_TENANT";
        public const string Resolve = "CAN_RESOLVE_TENANT";
        public const string ManageDomains = "CAN_MANAGE_TENANT_DOMAINS";
        public const string ManageMembers = "CAN_MANAGE_TENANT_MEMBERS";
    }

    public static class Audit
    {
        public const string Type = nameof(Audit);
        public const string View = "CAN_VIEW_AUDIT";
        public const string Export = "CAN_EXPORT_AUDIT";
        public const string Manage = "CAN_MANAGE_AUDIT";
    }

    public static class Billing
    {
        public const string Type = nameof(Billing);
        public const string View = "CAN_VIEW_BILLING";
        public const string Manage = "CAN_MANAGE_BILLING";
        public const string CreateSubscription = "CAN_CREATE_SUBSCRIPTION";
        public const string UpdateSubscription = "CAN_UPDATE_SUBSCRIPTION";
        public const string CancelSubscription = "CAN_CANCEL_SUBSCRIPTION";
        public const string ViewPayments = "CAN_VIEW_PAYMENTS";
        public const string ManagePayments = "CAN_MANAGE_PAYMENTS";
        // Set any account's plan by hand (platform admins only), for example after a cash payment.
        public const string GrantSubscription = "CAN_GRANT_SUBSCRIPTION";
    }

    public static class Department
    {
        public const string Type = nameof(Department);
        public const string View = "CAN_VIEW_DEPARTMENT";
        public const string Manage = "CAN_MANAGE_DEPARTMENT";
    }

    public static class EmailTemplate
    {
        public const string Type = nameof(EmailTemplate);
        public const string View = "CAN_VIEW_EMAIL_TEMPLATE";
        // Edit this tenant's overrides.
        public const string Manage = "CAN_MANAGE_EMAIL_TEMPLATE";
        // Edit the platform defaults every tenant falls back to.
        public const string ManageDefaults = "CAN_MANAGE_EMAIL_TEMPLATE_DEFAULTS";
    }

    // AI translation of multi-language content (2026-11-28): email templates, Help Center articles, lessons.
    public static class Translation
    {
        public const string Type = nameof(Translation);
        public const string Use = "CAN_USE_AI_TRANSLATION";
    }

    // Email campaigns (2026-11-28): promotions and announcements to the workspace, departments or people.
    public static class EmailCampaign
    {
        public const string Type = nameof(EmailCampaign);
        public const string View = "CAN_VIEW_EMAIL_CAMPAIGNS";
        // Create, edit, test, send, schedule, cancel, duplicate and delete campaigns.
        public const string Send = "CAN_SEND_EMAIL_CAMPAIGNS";
    }

    public static class Legal
    {
        public const string Type = nameof(Legal);
        // Edit and publish the Privacy Policy and Terms of Use (platform-wide).
        public const string Manage = "CAN_MANAGE_LEGAL_DOCUMENTS";
    }

    public static class Navigation
    {
        public const string Type = nameof(Navigation);
        // Arrange this tenant's menu groups (for everyone in the tenant).
        public const string Manage = "CAN_MANAGE_NAVIGATION";
    }

    public static class Jobs
    {
        public const string Type = nameof(Jobs);
        // See and change when background jobs run, run one now, and read their history (platform-wide).
        public const string Manage = "CAN_MANAGE_JOBS";
    }

    public static class AgentPlugins
    {
        public const string Type = nameof(AgentPlugins);
        // Keep the plugin catalog every workspace picks from (platform-wide).
        public const string ManageCatalog = "CAN_MANAGE_PLUGIN_CATALOG";
    }

    /// <summary>The customer inbox: conversations from messaging channels (2026-12-07).</summary>
    public static class Inbox
    {
        public const string Type = nameof(Inbox);
        // Read customer conversations, take them over from the agent and reply; Owner and Admin by default.
        public const string Use = "CAN_USE_CUSTOMER_INBOX";
    }

    public static class HelpCenter
    {
        public const string Type = nameof(HelpCenter);
        public const string View = "CAN_VIEW_HELP_CENTER";
        public const string Manage = "CAN_MANAGE_HELP_CENTER";
    }
}
