# Phase 19: Approving outside tool calls, personal accounts

> Phase 22 replaced P2 (personal accounts) with plugins: the account functions, providers and table are gone
> ([phase-22-plan.md](phase-22-plan.md)). P1 (approvals) stands.

Source: the user on 2026-11-22, after Phase 18: build approval of outside tool calls and personal
signed-in accounts now (image generation later), with approval modes like a coding assistant's
"Manual permissions / Assisted permissions (recommended) / Allow all". Status: **built (2026-11-22)**; live
checks pending (below).

## Decisions

- P19-D1: each MCP connector has an approval mode set by administrators:
  - **Ask every time** (manual): every call waits for the person, unless they chose "Always allow"
    for that tool of that connector.
  - **Assisted** (default, recommended): tools the server marks read-only (MCP `readOnlyHint`) run
    without asking; any other call waits for the person. Lumora trusts the server's annotations; it
    does not run a separate risk model (that would cost a model call per tool call).
  - **Allow all**: calls never wait (Phase 18 behaviour). The form warns.
  The tool exposure (only read-only tools, or only listed tools, or all) stays as in Phase 18, but a
  connector no longer has to limit its tools, because calls that change data can now be confirmed.
- P19-D2: a waiting call shows a card in the chat with the server, tool and arguments: Allow, Always
  allow (this person, this connector, this tool; managed in the memory-like "Allowed tools" list),
  Deny. The session waits like a clarification (`WaitingForInput`); the decisions resume the same
  model turn. A denied call is reported to the model, which answers without it.
- P19-D3: only direct chat can ask. Groups, evaluations and automations get "Allow all" connectors
  in full, "Assisted" connectors with read-only tools only, and no "Ask every time" connectors.
- P19-D4: personal accounts are per person (not per workspace): Microsoft (Graph) and Google, read
  only (mail, calendar, files), connected with OAuth 2.0 (authorization code with PKCE, offline
  access). Refresh tokens are stored protected. Agents use them through three opt-in functions,
  `mail.search`, `calendar.list`, `drive.search`, only in the person's own direct chats (never in
  groups, evaluations or automations), always with the account of the person chatting.
- P19-D5: the OAuth apps come from configuration (`PersonalAccounts:Microsoft`, `PersonalAccounts:
  Google`), falling back to the sign-in apps (`ExternalAuth`); a provider is offered only when its
  app is configured. The owner registers the redirect URI
  `{api}/api/personal-accounts/{provider}/callback` and the read-only scopes.

## Tasks

### P1 Approval of outside tool calls

- [x] Platform: `AiMcpServer.Approval` (never, all but read-only through `ToolsNeverRequiringApproval.IsReadOnly`,
  always); `mcp_approval_request` items reach the completion as `McpApprovalRequests`;
  `FoundryChatRequest.McpApprovals` continues the turn with `mcp_approval_response` items (with or without
  function outputs).
- [x] Core: `AgentConnectors.ApprovalMode` (Assisted default, Ask, AllowAll); `AgentConnectorToolGrants`
  ("Always allow" per person, connector and tool; removed with the connector or account); the resolver
  keeps the mode and the person's grants in direct chat and, without a person, leaves out Ask connectors
  and limits Assisted ones to read-only tools. `AgentRunLoop.SplitApprovals` approves AllowAll and
  remembered calls itself and continues; other calls pause the run (`AgentRunPaused.Approvals`, with the
  run's own decisions in `AutoApprovals`); without session signals (groups, evaluations) they are denied.
  Chat stores them with the pending call (message kind `Approval`, session events
  `approval.requested` and `approval.decided`), returns `pendingApprovals` with the session and `approvals`
  on the stream's completion, and resumes only with one decision per waiting call
  (`SendAgentChatMessageRequest.Approvals`; `ApprovalsRequired`, `NoApprovalWaiting`). Connectors no
  longer have to limit their tools. API: `GET/DELETE /api/agent-connectors/allowed-tools[/{id}]`.
- [x] Web: approval mode in the connector form (three cards, Assisted recommended, Allow all in red), the
  mode on each connector row; the approval card in chat (tool, server, arguments; Allow, Always allow,
  Deny; one call decides on click, several are sent together); Settings › Account › Always-allowed tools.

### P2 Personal accounts

- [x] Core: `UserAccountConnections` (per person and provider; refresh and access tokens protected);
  `PersonalAccountService` (PKCE S256, encrypted ten-minute state with the person, provider, verifier and
  return path; only relative return paths; refresh a minute before expiry; revoke on disconnect for Google);
  Microsoft Graph and Google clients (mail search and read, calendar view, file search and text of text
  files and Google Docs/Sheets/Slides); `mail.search`, `calendar.list`, `drive.search` (opt-in, offered only
  in a person's own chat, ids tagged with the provider); a runtime section "The person's own accounts".
  API `/api/personal-accounts` (list, `{provider}/connect`, anonymous `{provider}/callback`, disconnect;
  CAN_CHAT_WITH_AGENT). Configuration `PersonalAccounts` falls back to `ExternalAuth` apps and the e-mail
  base URLs.
- [x] Web: Settings › Account › Connected accounts (connect, disconnect, the outcome after the redirect);
  Email, Calendar and Files functions (opt-in).

### P3 Migration, tests, documentation

- [x] Product migration `20261122155233_Phase19ApprovalsPersonalAccounts` (one column, two tables);
  peers told first; applied locally after a backup
  (`local/db-backups/pre-phase19-approvals-accounts-20261122225239.dump`). The product's endpoint test
  lists the OAuth callback as public.
- [x] Tests: platform 145 (`McpTests` approval policies, requests, decisions, continuation rules); Core 852,
  7 skipped (`Phase19Tests`, `Phase19PersonalAccountTests`, the chat approval round trip in
  `AgentChatTests`); product 869, 4 skipped, no pending model changes; web 246 (`toolApproval`), typecheck
  and lint clean; AI appkit 101; `lumora-language-web` typecheck clean.
- [x] Documentation: this plan, agent-runtime, todo.
- [x] Fix (2026-11-23, found in the first live check): Azure ends a turn with only the `mcp_approval_request`, and the
  platform treated a turn without text or function calls as an empty response (`ProviderUnavailable`). A turn with
  approval requests now counts as a result (`McpTests.A_turn_that_only_asks_for_approval_is_a_result`); platform 146.
  Live skills (`skills.load`, `skills.read_file`) and `memory.update` turns had already succeeded.
- [x] Fix (2026-11-23, second live check): Allow resumed the turn and Azure asked again for the next call
  (`microsoft_docs_fetch`), but the SSE `complete` frame left out `approvals`, so the chat showed no card until a reload
  (the first card came from re-reading the session). The frame now carries them (`AgentChatHttpTests`). A turn that hits
  the deployment's rate limit (`rate_limit_exceeded`, seen with long Notion results) now ends with `ModelBusy` and a
  "try again in a minute" message instead of the general error (platform 149, Core 867, product 869, web 247).

## Pending verification

| Item | Needs |
| --- | --- |
| ~~Azure returns `mcp_approval_request` and accepts `mcp_approval_response` in a conversation~~ | Done 2026-11-23: the owner's check with Microsoft Learn in Ask mode passed after the two fixes above |
| ~~Microsoft and Google sign-in and data calls~~ (replaced by Phase 22 plugins) | The owner's OAuth apps (redirect URI `{api}/api/personal-accounts/{microsoft,google}/callback`, read-only scopes Mail.Read, Calendars.Read, Files.Read, gmail.readonly, calendar.readonly, drive.readonly); Google keeps the app in test mode with listed test users until verification |
| Approval card, connector form, connected accounts in the browser | Restart the API and the web app (clear `.next/dev`) |
