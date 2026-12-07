using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.Agents.Plugins;

// Phase 20 (P20-D4): public remote MCP servers known to work with MCP authorization, checked on 2026-11-22 (protected
// resource and authorization server metadata, PKCE S256; self-registration where marked). Phase 22: Google's own Workspace
// servers (checked 2026-11-23) replace the built-in mail, calendar and file functions; they need an OAuth client from a Google
// Cloud project with the Gmail, Calendar or Drive MCP API enabled, and start with read-only scopes. Administrators add an entry as a
// plugin and may change it. Names and addresses only: no logos are bundled.
// Phase 22: these are the catalog's first rows (seeded with fixed IDs); platform administrators keep the list from then on
// (Admin › Plugin catalog). Services without self-registration name the configured sign-in app they use.
public static class AgentPluginCatalog
{
    private const AgentConnectorAuthMode Personal = AgentConnectorAuthMode.Personal;
    private const AgentConnectorAuthMode Shared = AgentConnectorAuthMode.Shared;

    public static readonly IReadOnlyList<AgentPluginCatalogEntry> Entries =
    [
        new("canva", "Canva", "Canva", "Design", "https://mcp.canva.com/mcp",
            "Search, create, autofill and export the person's Canva designs.", Personal, false),
        new("notion", "Notion", "Notion", "Notes & docs", "https://mcp.notion.com/mcp",
            "Search, read and update pages and databases in the person's Notion workspace.", Personal, false),
        new("linear", "Linear", "Linear", "Issues & projects", "https://mcp.linear.app/mcp",
            "Find, create and update Linear issues, projects and comments.", Personal, false),
        new("atlassian", "Atlassian", "Atlassian", "Issues & projects", "https://mcp.atlassian.com/v1/mcp",
            "Search, read and update Jira issues and Confluence pages.", Personal, false),
        new("figma", "Figma", "Figma", "Design", "https://mcp.figma.com/mcp",
            "Read Figma files and frames as context for design and code.", Personal, false),
        new("sentry", "Sentry", "Sentry", "Engineering", "https://mcp.sentry.dev/mcp",
            "Look up Sentry issues, errors and releases.", Personal, false),
        new("paypal", "PayPal", "PayPal", "Payments", "https://mcp.paypal.com/mcp",
            "Work with PayPal invoices, orders and transactions.", Personal, false),
        new("webflow", "Webflow", "Webflow", "Websites", "https://mcp.webflow.com/mcp",
            "Read and update Webflow sites, pages and CMS collections.", Personal, false),
        new("zapier", "Zapier", "Zapier", "Automation", "https://mcp.zapier.com/api/mcp/mcp",
            "Run the actions the person set up in Zapier across thousands of apps.", Personal, false),
        new("intercom", "Intercom", "Intercom", "Customer support", "https://mcp.intercom.com/mcp",
            "Search Intercom conversations, contacts and help articles.", Personal, false),
        new("github", "GitHub", "GitHub", "Engineering", "https://api.githubcopilot.com/mcp/",
            "Read repositories, issues and pull requests. Uses the GitHub OAuth app from the server configuration.", Personal, true, null, "github"),
        new("hubspot", "HubSpot", "HubSpot", "Sales & CRM", "https://mcp.hubspot.com",
            "Read and update HubSpot contacts, companies and deals. Uses the HubSpot app from the server configuration.", Personal, true, null, "hubspot"),
        new("gmail", "Gmail", "Google", "Email & calendar", "https://gmailmcp.googleapis.com/mcp/v1",
            "Search and read the person's Gmail.", Personal, true, "https://www.googleapis.com/auth/gmail.readonly", "google"),
        new("google_calendar", "Google Calendar", "Google", "Email & calendar", "https://calendarmcp.googleapis.com/mcp/v1",
            "Read the person's Google Calendar events.", Personal, true, "https://www.googleapis.com/auth/calendar.readonly", "google"),
        new("google_drive", "Google Drive", "Google", "Files", "https://drivemcp.googleapis.com/mcp/v1",
            "Search and read files in the person's Google Drive.", Personal, true, "https://www.googleapis.com/auth/drive.readonly", "google"),
        new("microsoft_learn", "Microsoft Learn", "Microsoft", "Docs", "https://learn.microsoft.com/api/mcp",
            "Search the official Microsoft documentation (Azure, .NET, Microsoft 365). No sign-in.", Shared, false),
        new("cloudflare_docs", "Cloudflare docs", "Cloudflare", "Docs", "https://docs.mcp.cloudflare.com/mcp",
            "Search the Cloudflare developer documentation. No sign-in.", Shared, false),
    ];

    // Fixed IDs of the seeded rows (never change them).
    public static Guid SeedId(int index) => new($"0198d0a0-0000-7000-8000-{index + 1:D12}");

    public static readonly DateTime SeededAt = new(2026, 11, 23, 0, 0, 0, DateTimeKind.Utc);
}
