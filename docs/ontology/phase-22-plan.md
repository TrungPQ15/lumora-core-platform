# Phase 22: Personal accounts are plugins; connecting happens in settings

Source: the user on 2026-11-23, after testing Phases 19-21: "Connected accounts is a plugin too; why keep it separate and
handle it in code? Make it a plugin." and "Why does the chat show the connect bar? If the person asks for something not
connected, guide them to connect it; the plugins section lists the supported plugins with Connect or Disconnect."
Status: **built (2026-11-23)**; Google sign-in pending (below).

## Discovery check (2026-11-23, metadata only)

| Service | Server | Sign-in |
| --- | --- | --- |
| Gmail, Google Calendar, Google Drive | `https://{gmail,calendar,drive}mcp.googleapis.com/mcp/v1` (Google's own) | Protected resource metadata names `accounts.google.com` (PKCE S256); no self-registration, so an OAuth client from Google Cloud with the product's MCP API enabled |
| Outlook, OneDrive | Microsoft's Work IQ MCP servers need a Microsoft 365 Copilot licence (preview) | Not in the catalog; a workspace can add any MCP server as a plugin |

## Decisions

- P22-D1 (replaces P19-D4, P19-D5 and P20-D5): there are no built-in account functions. `mail.search`, `calendar.list` and
  `drive.search`, the Microsoft Graph and Google clients, `/api/personal-accounts` and `UserAccountConnections` are removed;
  agents that had chosen those functions lose them. Gmail, Google Calendar and Google Drive are catalog plugins ("Each
  person", publisher Google) that need an app registered beforehand and start with read-only scopes.
- P22-D2: a plugin's scopes are set by administrators (space-separated, up to 1,000 characters); empty asks for every scope
  the server lists, as before. Catalog entries may suggest scopes. Google sign-in adds `access_type=offline` and
  `prompt=consent` so Google issues a refresh token.
- P22-D3 (replaces the chat part of P20-D3): the chat no longer shows Connect buttons. When an agent's plugin is not
  connected, "## Plugins to connect" tells the model to send the person to Settings › Account › Your plugins (a link to
  `/settings?section=account`), where every "Each person" plugin has Connect or Disconnect.
- P22-D4: plugin sign-in reads `AgentPlugins:PublicApiBaseUrl` and `AgentPlugins:PublicWebBaseUrl`, falling back to the
  e-mail base URLs (the `PersonalAccounts` section is gone).
- P22-D5 (the user, same day: "client ID and secret belong in Key Vault, or the env file in development, not in a form"):
  apps registered beforehand live in configuration, `AgentPlugins:Apps:{name}:ClientId` and `ClientSecret` (Key Vault secret
  `AgentPlugins--Apps--{name}--ClientSecret` in production, `dotnet user-secrets` or environment variables
  `AgentPlugins__Apps__{name}__ClientSecret` in development). A plugin names its app (`OAuthAppName`); the form has no client
  ID or secret fields and the database stores none for such plugins. One app serves every plugin of that service (Gmail,
  Calendar and Drive share `google`). Clients Lumora registers itself (RFC 7591) are still stored, protected, with the plugin.
- P22-D6 (the user: "where do I manage the catalog?"): the catalog is data, kept by platform administrators in
  Admin › Plugin catalog (`/admin/plugins`, permission 93 `CAN_MANAGE_PLUGIN_CATALOG`, SuperAdmin): add, edit, hide, delete.
  Entries name their sign-in app; the page shows which apps the server has configured and the redirect address. Workspaces
  see only enabled entries; changing or removing an entry leaves the plugins workspaces already added alone. The table is
  seeded with the 17 entries checked earlier (fixed IDs).

## Tasks

- [x] Core: personal account code removed (entity, repository, providers, service, functions, controller, options); the MCP
  OAuth client and the GitHub skill fetcher moved to `Infrastructure/Features/Agents/Plugins` (HTTP client `AgentPlugins`).
  `SaveAgentConnectorRequest.OAuthScopes` and `AgentConnectorResponse.OAuthScopes`; catalog entries with `Scopes` (17 servers:
  Gmail, Google Calendar, Google Drive added); Google's offline-access parameters; "## Plugins to connect" links to the
  settings. `AgentPluginOptions`.
- [x] Product: migration `20261123053158_Phase22PluginAccounts` drops `UserAccountConnections` and deletes the removed
  functions from `AgentOntologyFunctions`; peer told first; applied locally after a backup
  (`local/db-backups/pre-phase22-plugin-accounts-20261123123119.dump`). The endpoint test no longer lists the accounts callback;
  the example settings name `AgentPlugins`.
- [x] SDK and web: personal account types, calls and panel removed; Always-allowed tools in its own panel; the chat's Connect
  bar removed; the plugin form asks for scopes (catalog entries prefill them); the Email, Calendar and Files functions are gone
  from the Functions tab; messages in five languages.
- [x] Catalog and configured apps (P22-D5, D6): `AgentPluginCatalog` table (seeded), `AgentConnectors.OAuthAppName`, permission
  93; `AgentPluginCatalogService` and `/api/admin/plugin-catalog`; `GET /api/agent-connectors/catalog` reads enabled entries and
  lists configured app names; sign-in, token exchange and refresh use the configured app. Migration
  `Phase22PluginCatalog`, peer told first, applied after a backup (`local/db-backups/pre-phase22-plugin-catalog-20261123130946.dump`).
  Web: Admin › Plugin catalog page (list with ⋯ menu, dialog, configured apps), the plugin form's app picker, catalog entries
  whose app is missing cannot be added. Core 863, product 869, web 248, AI appkit 101.
- [x] Tests: Core 862 (7 skipped; Phase 20 tests for chosen scopes, Google offline access, the settings link and the Google
  catalog entries); product 869 (4 skipped), no pending model changes; web 248; AI appkit 101; `lumora-language-web`
  typecheck clean.

## Pending verification

| Item | Needs |
| --- | --- |
| A person signs in to Gmail (or Calendar, Drive) and an agent reads their mail | The owner's Google Cloud project: enable the Gmail MCP API (and Calendar or Drive), an OAuth client of type Web with the redirect `{api}/api/agent-connectors/oauth/callback` and the read-only scopes on the consent screen (test users while unverified); its ID and secret in `AgentPlugins:Apps:google` (user secrets); then one `gpt-5.6-luna` turn |
| Admin › Plugin catalog in the browser | A SuperAdmin session |
| Gmail tools answer (2026-11-23: sign-in, token and the Azure call to `gmailmcp.googleapis.com` worked; Google refused the tool) | Google's Workspace MCP servers are in preview: the Cloud project must be enrolled in the Google Workspace Developer Preview Program (developers.google.com/workspace/preview); then one luna turn |
| The agent sends the person to Settings when a plugin is not connected | One luna turn with an "Each person" plugin the person has not connected |
