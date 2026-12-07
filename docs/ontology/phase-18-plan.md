# Phase 18: Connectors (MCP), memory, thinking switch

Source: the user's question after web search (2026-11-22): "what else important is missing, like
web search? Build it", and the Architecture Center pages (ontology system, AIP architecture,
interoperability; copies in `local/notes/palantir-architecture`). Status: **built (2026-11-22)**;
live checks pending (below).

## Gap review (2026-11-22)

Compared with Palantir AIP (Architecture Center, AIP section) and the agent tools of common chat
assistants:

| Capability | Lumora | Decision |
| --- | --- | --- |
| Web search | Built 2026-11-22 (`web.search`) | Done |
| Code, files, charts | `files.analyze` | Exists |
| Documents and records | `knowledge.search`, `objects.query`, actions with confirmation | Exists |
| Images and PDF in chat | Read inline | Exists |
| Schedules, object events, webhooks, agents started by automations | Phase 8 and 16 automations | Exists |
| Outside tools (Palantir MCP; "connectors" elsewhere) | Missing | **P1: connectors over MCP** |
| Remembering the person across conversations | Missing | **P2: memory** |
| Showing the model's thinking | Needs a hand-written metadata key on the deployment | **P3: a switch in the deployment form** |
| Image generation | Missing | Not built: needs an Azure `gpt-image` deployment (a new Azure resource, owner's approval) |
| Ask the person before each outside tool call | Missing | Later: v1 limits tools instead (P18-D2) |
| Signed-in personal connectors (Outlook, SharePoint, Gmail) | Missing | Later: needs OAuth per person |

The Architecture Center adds no agent capability beyond the AIP section read on 2026-11-19; its
themes (data, logic, action, security; interoperability through REST, webhooks and MCP) are
covered by the existing design, except MCP (P1).

## Decisions

- P18-D1: a connector is a tenant resource managed by administrators: a remote MCP server (https
  URL), a short label, a description for the model, and an optional access token kept encrypted
  (Data Protection, never returned). Agents choose connectors in their session setup
  (`connectors`, at most 5), so a published version freezes the choice, as skills.
- P18-D2: no per-call approval in v1. A connector offers either only the server's read-only tools
  (default; MCP `readOnlyHint`) or only the tools an administrator lists by name. Calls never wait
  for approval (`require_approval: never`).
- P18-D3: the provider calls the MCP server (Azure, hosted `mcp` tool), so the server must be
  reachable from the internet; each call is a trace step (`connectors.call`, server and tool,
  arguments as input, the result as output).
- P18-D4: memory is personal: per person and agent, seen and deleted only by that person, never
  used in groups, evaluations or automations. The agent saves and forgets through `memory.update`
  (opt-in function); remembered facts are listed in its instructions. At most 30 per person and
  agent, 300 characters each.
- P18-D5: the thinking switch writes the existing `supportsReasoningSummary` metadata key.

## Tasks

### P1 Connectors (MCP)

- [x] Platform: `FoundryChatRequest.McpServers` (`AiMcpServer`: label, https URL, description, token,
  read-only filter or tool names); hosted `mcp` tool with `require_approval: never`; each call is an
  `AiHostedToolCall` of kind `Mcp` (`Name` = `label.tool`, arguments, output or error); a server whose
  tools could not be listed is one failed call `label.list_tools`. Invalid servers fail before any call
  (`InvalidMcpServer`).
- [x] Core: `AgentConnectors` (per workspace, label unique, token protected with the integration
  secret protector, public https only: no loopback, private or link-local address); API
  `/api/agent-connectors` (list: CAN_VIEW_AGENT; add, change, remove: CAN_MANAGE_AGENT_TOOLS);
  `connectors` in session setup (at most 5, frozen with versions); `IAgentConnectorResolver` skips
  disabled, deleted and undecryptable connectors and those that are neither read-only nor list tools;
  `connectors.call` system function traces each call (input summary `label.tool`, arguments, output,
  `ConnectorCallFailed`); "## Connectors" runtime section; direct chat, groups and evaluations. The
  group coordinator is told which members use connected services.
- [x] Web: Settings › Agents › "MCP connectors" (list with ⋯ menu, add or edit dialog, write-only
  token, read-only switch, tool list); the agent's Functions tab lists the workspace connectors (at
  most 5).

### P2 Memory

- [x] Core: `AgentMemories` (person, agent, content, the conversation it came from; removed with the
  agent or the account); `memory.update` (remember up to 3 facts, forget by label M1, M2, ...;
  at most 30 per person and agent; changes saved with the reply); "## Memory" runtime section lists
  the person's memories; offered only in direct chat (not groups, evaluations or automations); API
  `GET/DELETE /api/agents/{id}/memories[/{memoryId}]`, own memories only. Agent lists say
  `usesMemory`.
- [x] Web: the "Memory" function on the Functions tab (opt-in); a "Memory" button in the chat
  header of agents that use it, with Forget per item and Forget everything.

### P3 Thinking switch

- [x] Web: "Show thinking summary" in the chat deployment form edits the metadata JSON (disabled while
  the JSON is not an object).

### P4 Migration, tests, documentation

- [x] One product migration, `20261122145439_Phase18ConnectorsMemory` (two new tables, nothing
  else); peers told first (both had no model changes); applied to the local database after a backup
  (`local/db-backups/pre-phase18-connectors-memory-20261122215451.dump`).
- [x] Unit tests; Core, platform, product and web suites.
- [x] Documentation: agent-runtime, todo, the platform's `lumora-ontology.md`.

Also fixed while building (found in review):

- `web.search` was left out of group runs (`AgentGroupRunProcessor.GroupFunctions`) although the
  coordinator was told members could search; it is now offered in groups.
- The agent editor preselected `web.search` for new agents (the web's opt-in list missed it); it
  and `memory.update` are now opt-in in the web as in the API.

## Evidence log

- 2026-11-22: `Lumora.AI.Platform` 141 passed (`McpTests`, `WebSearchTests`); `Lumora.Core.Tests` 840
  passed, 7 skipped (`Phase18Tests`: token protection and write-only token, label and URL rules,
  read-only or listed tools, resolution order and skipping, setup rules and version snapshot,
  instructions, memory save, forget and limits, own memories only, opt-in and group functions;
  `AgentChatTests`: connectors sent with tokens and traced, memory listed for its owner only);
  `Lumora.Language.Tests` 869 passed, 4 skipped, no pending model changes; `lumora-core-web` 243
  passed (`phase18Forms`), typecheck and lint clean; AI appkit 101 passed; `lumora-language-web`
  typecheck clean.

## Pending verification

| Item | Needs |
| --- | --- |
| Azure accepts the hosted `mcp` tool for `gpt-5.6-luna` and calls a public server | One luna turn with an agent that uses a public, free MCP server (for example a documentation server); the step `connectors.call` in the trace |
| `memory.update` chosen by the model | One luna turn where the person shares a preference; the memory dialog lists it |
| Thinking summary shown for luna | Switch on, one luna turn |
| Settings › Agents › MCP connectors, Functions tab, chat Memory button in the browser | Restart the API and the web app (clear `.next/dev`: new utility classes) |
