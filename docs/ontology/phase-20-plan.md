# Phase 20: Plugins (connectors people sign in to, skills packs)

Source: the user on 2026-11-22, comparing Lumora with the plugin directory of a chat assistant: clicking
"+" on a connector sends the person to the service's sign-in page (OAuth for remote MCP servers), and the
list is curated ("by Google", "by Canva"). "The list is customised in admin." Status: **built (2026-11-23)**; live sign-in pending (below).

## Discovery check (2026-11-22, metadata only, nothing registered)

| Service | Sign-in | Self-registration (RFC 7591) |
| --- | --- | --- |
| Canva, Notion, Linear, Atlassian, Figma, Sentry, PayPal, Webflow, Zapier, Intercom | OAuth 2.1, PKCE S256 | Yes |
| GitHub, HubSpot | OAuth 2.1, PKCE S256 | No: an app registered beforehand |
| Microsoft Learn, Cloudflare docs | None | – |
| Asana (`/sse` gone), Stripe (no authorization server metadata) | – | Not in the catalog yet |

## Decisions

- P20-D1: a **plugin** is the Phase 18 connector extended: a remote MCP server (optional), skills
  (optional), who publishes it, a category and an icon address. A plugin with only skills adds instructions
  to the agents that choose it. The tables keep their names (`AgentConnectors`).
- P20-D2: sign-in per plugin: **Shared** (no sign-in or one workspace token, as in Phase 18) or **Each
  person** (OAuth 2.1 with PKCE). For "Each person", saving the plugin discovers the authorization server
  (protected resource metadata, then authorization server metadata) and registers Lumora as a client when
  the server allows it; otherwise the administrator enters the client ID and secret of an app registered
  beforehand with Lumora's redirect address `{api}/api/agent-connectors/oauth/callback`.
- P20-D3: a person's token is used only in their own direct chat (like Phase 19 accounts): groups,
  evaluations and automations leave "Each person" plugins out. A plugin the person has not connected is not
  sent; the instructions name it and the chat shows **Connect** for it.
- P20-D4: Lumora ships a catalog of known public MCP servers (name, publisher, address, category, sign-in)
  that administrators add with one click and may edit; no logos are bundled (letter icons, or an icon
  address the administrator sets).
- P20-D5: the Phase 19 Microsoft and Google functions stay until those providers offer self-registration. *Replaced by
  P22-D1 (2026-11-23): they are removed; Google's own MCP servers are catalog plugins with an app registered beforehand.*
- *P20-D3's chat Connect buttons were replaced by P22-D3: the agent sends the person to Settings › Account › Your plugins.*

## Tasks

- [x] Core: plugin fields on `AgentConnectors` (`Publisher`, `Category`, `IconUrl`, `Skills` jsonb, `AuthMode`, OAuth client and
  endpoints; client secret protected); `AgentConnectorUserTokens` (per person and plugin, protected, cascade with the plugin
  or account). `McpOAuthHttpClient`: protected resource metadata (WWW-Authenticate `resource_metadata` or well-known),
  authorization server metadata (RFC 8414, then OpenID), PKCE S256 required, every metadata address public https; dynamic
  registration as a public client; code exchange and refresh with `resource` (RFC 8707). Saving an "Each person" plugin
  discovers the server and registers Lumora unless a client ID is given or one exists for the address; otherwise it asks
  for an app registered beforehand with the redirect address. `AgentPluginSignInService`: start (encrypted ten-minute
  state), anonymous callback `/api/agent-connectors/oauth/callback`, disconnect, refresh a minute before expiry, a refused
  refresh removes the sign-in. `ResolvePluginsAsync` returns servers (with the person's token), plugin skills (merged into
  the agent's; the agent's win) and plugins still to connect ("## Plugins to connect" in the instructions); without a
  person "Each person" plugins are left out. A plugin may carry only skills. Catalog of 14 servers
  (`AgentPluginCatalog`). API: `catalog`, `mine`, `{id}/connect`, `{id}/connection`; agent lists carry `pluginIds`.
- [x] Web: Settings › Agents › Plugins: "From catalog" (search, categories, Add), the form with publisher, category, icon
  address, sign-in (Each person or Shared; optional client ID and secret with the redirect address), skills; letter icons.
  Settings › Account › Your plugins (Connect, Disconnect, the outcome after the redirect). Chat: Connect buttons for the
  agent's plugins the person has not signed in to. Functions tab marks "Each person" plugins.
- [x] Migration `20261122173541_Phase20Plugins` (columns and one table), peers told first, applied locally after a backup
  (`local/db-backups/pre-phase20-plugins-20261123003547.dump`); the product's endpoint test lists the callback as public.
- [x] Tests: Core 858 (7 skipped; `Phase20Tests`: registration or app needed, skills-only plugins, PKCE and resource in the
  sign-in, tokens stored, refresh and dropped sign-ins, unattended runs, discovery and token exchange over fake HTTP);
  product 869 (4 skipped), no pending model changes; web 247; AI appkit 101; `lumora-language-web` typecheck clean.
  Lumora's discovery ran against the live servers (metadata only): Canva, Notion, Linear, Atlassian and Figma register
  themselves; GitHub and HubSpot need an app; Microsoft Learn needs no sign-in.

## Pending verification

| Item | Needs |
| --- | --- |
| ~~A person signs in to a plugin (for example Notion or Linear) and an agent uses it~~ | Done 2026-11-23: the owner connected Notion; `notion-search` and `notion-get-users` ran in chat |
| Services that accept only some clients (Canva passes `mcp_client_type`) | The same check per service |
