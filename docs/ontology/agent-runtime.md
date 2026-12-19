# Agent runtime

> Status: **Partial**. Agents, streaming chat, group orchestration, the tool
> loop, `knowledge.search` with citations, reasoning summaries, and the
> activity trace exist (Phase 1). Per-agent function selection and
> `files.analyze` over chat attachments exist (Phase 2). The ontology scope
> (Phase 3), `objects.query` (Phase 4), `actions.propose` with confirmation
> cards (Phase 5), action allow-lists and tools in group chat (Phases 7–8),
> and evaluation (Phases 8–9) exist too. Realtime voice runs no functions
> (decided 2026-11-16). See
> [current-state.md](current-state.md).

## Foundry pattern (decided 2026-11-19)

Microsoft Foundry offers two ways to run a prompt-style agent: a **saved prompt
agent** (a versioned resource created with `create_version`, invoked through an
agent reference) or the **Responses API called directly** with a model
deployment, for an application that "already owns the agent definition and
doesn't need a saved agent resource". Lumora uses only the second for text chat,
group chat and evaluation:

- An agent may offer several models, and the person picks one per message; a
  saved agent fixes the model per version.
- Tools change per turn (`knowledge.search` only with knowledge, the code
  interpreter with or without files, actions only when allowed).
- Instructions are composed per turn: the author's policy, ontology context,
  file lists and the file creation guide.
- Thousands of tenant agents need no provider resources to stay in sync.

What a saved agent would give (versions, traces, evaluation, identity) Lumora
keeps itself: the agent and its instruction `Policy-Version`, run traces,
evaluation suites and permissions. The Foundry Copilot harness and prompt-agent
optimization, which need a saved agent, are not used.

Realtime voice follows the same rule since 2026-12-19: a voice conversation
sends the agent's own definition to Azure Voice Live in model mode, and nothing
is saved at the provider (see `docs/voice-chat-plan.md`). The Agents page
action `POST /api/agents/{id}/provision` (permission `CAN_PROVISION_AGENT`;
names kept for compatibility) creates nothing in Foundry. It records the
provider binding, whose vector store holds the agent's knowledge files.

## Session inputs and variables (Existing, Phase 16 P1)

After Palantir's Agent Builder, an agent may carry a **session setup**
(`Agents.SessionSetup`, `AgentSessionSetup`):

- **Inputs** (text, number, date, yes/no, object key; required or optional)
  are given when a chat session starts and stored on it
  (`AgentChatSessions.Inputs`); evaluation cases carry their own values. A new
  session without a required input is refused; sessions from before the agent
  had inputs are not asked for them.
- **Variables** run in order before every model call, with the person's
  permissions (`AgentSessionPreparer` through `QueryInScopeAsync`): a query
  over an object type (filters may use `$input.name`; a filter on an optional
  input that was not given is skipped) or the objects linked from an earlier
  variable. Their objects carry run-wide citation markers. Hidden variables are
  not shown to the model. A variable never applies an action (P16-D1).
- **Placeholders**: the author may write `{{input.name}}` and `{{var.name}}`
  in the instructions; only those placeholders are filled, the rest of the
  author's text is unchanged. Visible variables not referenced and the input
  values are appended as `## Session inputs` and `## Prepared data`, marked as
  data, not instructions.
- `objects.query` takes `fromVariable` to query only a variable's objects
  (Palantir's deterministic tool input).
- **Object scope**: a list of object types and, per type, properties narrows
  the agent's model (`AgentObjectScopeNarrowing`): other types and their links
  disappear for the agent, and excluded properties become a restricted group no
  role may see, so the engine strips them from rows and refuses filters on them.
- **Initial message**: the task when a session starts without a typed message
  (chat's Start button; automations later).
- **Preview**: `POST /api/agents/{id}/session-preview` (Update access) runs the
  saved inputs and variables without a model call; the agent editor shows each
  variable's objects or error and the instructions the model would receive.

## Session state, output and versions (Existing, Phase 16 P2–P4)

Built 2026-11-19; the live check (`dev-tools/e2e/agent-session-state-live.mjs`)
is pending.

- **States** (`AgentChatSessions.State`): `Idle`, `WaitingForInput` (the agent
  asked a question) and `Completed` (the agent returned its output; the session
  takes no more messages). `Origin` is `Chat` or `Automation`.
- **Asking the person** (`clarification.request`, opt-in per agent, P16-D6,
  P16-D9): the agent asks for every missing detail at once as a form of up to 8
  typed fields (`text`, `longText`, `number`, `date`, `time`, `dateTime`,
  `yesNo`, `choice`, `multiChoice`; options only on choice fields, `allowOther`
  adds "Other" with a text box, `required`, `placeholder`). The first successful
  call pauses the run loop. A readable copy is stored as an assistant message of
  kind `Clarification`; the pending call (call id, intro, fields and the results
  of the turn's other calls) in `PendingCall`. Sessions and the stream's
  `completed` event carry the form (`pendingQuestion`, `question`). The chat
  shows it in place of the message box; Submit sends `answers` by field id
  (tool result `{"answers": {...}}`) with a readable `message`. A plain message
  is returned as `{"answer": ...}`. Files cannot be sent with an answer.
- **Continuing after a decision** (P16-D7): when the person confirms or rejects
  a proposal in a direct chat, the chat sends `continueAfterProposalId`. The
  decision reaches the model as an event ("not a message from the person") and
  is shown as a note (message kind `Event`). Agents still never apply actions
  themselves (P16-D1).
- **Typed output**: a setup with `output` fields (text, number, yes/no, one of
  a list; at most 20; needs an initial message) offers the system function
  `session.output`, whose JSON schema comes from the fields. A valid call ends
  the run and the session (`Completed`, `Output` stored); a reply without it
  gets one reminder turn, then fails with `OutputMissing`. Chat shows a result
  card.
- **Event log** (`AgentSessionEvents`, numbered per session): `session.started`,
  `message.user`, `message.assistant`, `clarification.asked`,
  `clarification.answered`, `proposal.decided`, `output.returned`,
  `version.changed`, `run.failed`; actor `Person`, `Agent`, `Automation` or
  `System`. Payloads hold ids and short values, never prompts or file contents.
- **Versions** (`AgentVersions`, P16-D8): each publish snapshots instructions,
  functions, ontology scope and session setup. A new session pins the latest
  version; an idle session may move to a newer one
  (`POST /api/agents/{id}/chat/sessions/{sessionId}/version`, logged as
  `version.changed`). Unpublished agents run their current definition. Models
  are not part of a version.
- **Run agent** automation effect (`RunAgent`: `effect.agent` and
  `effect.parameters` mapping input names to values from the trigger): starts a
  session as the automation's principal, with the agent's initial message,
  origin `Automation`.
- **Send event to session** effect (`SendSessionEvent`: `effect.agent`,
  `effect.message` with `{object}`, optional `effect.session` as a session id or
  `$object.property`; without it the newest open session): only idle sessions
  the principal's automations started; a person's chat never takes one. The
  event reaches the model as "not a message from the person", shows as a note
  and is logged as `event.received`. The automation editor has a form for both
  agent effects that writes them into the automation's JSON.
- **Sessions view** (P16-D2): `GET /api/agents/{id}/sessions` (Agent.Update)
  lists automation sessions only; personal chats are never listed.
  `GET /api/agents/{id}/sessions/{sessionId}/timeline` (Agent.Chat) returns the
  events and the messages they name to the session's owner, or to a manager for
  non-chat sessions. The agent catalog's row menu opens it (Sessions), with
  state filters, title search and a point-in-time view ("As of" an event); the
  owner opens the same timeline from the chat header.

## Conversation starters, skills and feedback (Existing, Phase 17)

After Chatbot Studio and AIP skills ([phase-17-plan.md](phase-17-plan.md)).

- **Conversation starters**: the session setup holds a message box placeholder
  (`inputPlaceholder`, up to 120 characters) and up to four example prompts
  (`starterPrompts`). The agent list for chat returns them; an empty new chat
  shows the prompts as buttons that send the prompt as the first message. They
  never reach the model as instructions.
- **Skills**: up to ten per agent in the session setup (`name` in lowercase
  letters, digits and `-`; `description` up to 300 characters; `content`, Markdown,
  up to 8,000). A published version freezes them with the instructions. The system
  function `skills.load` is offered whenever the agent has skills (chat, groups,
  evaluations), without being selected. The skill names are the `enum` of its
  `name` parameter and the descriptions are in that parameter's description, so
  they sit in the stable tool definitions (cacheable) and a body reaches the model
  only when loaded. The runtime adds a short "Skills" section and tells the model
  that a loaded skill holds its author's instructions, the only function result it
  follows. An agent with only skills gets no data-grounding rules. The run trace
  shows each `skills.load` call; evaluation cases may expect it.
- **Feedback**: the owner of a chat rates an answer helpful or not helpful
  (`PUT .../chat/sessions/{sessionId}/messages/{messageId}/feedback`, Agent.Chat;
  null clears). History returns the rating. The agent's managers (Update) see
  counts only (`GET /api/agents/{id}/feedback/summary`: all time and the last 30
  days, with the helpful rate; ratings in deleted chats leave the counts). A person
  lists their own rated answers (`GET /api/agents/{id}/feedback/mine?rating=`) and
  adds one to a suite as a case through the existing promotion (personal data
  removed).

## Agent definition

An agent is configuration owned by Lumora. Every agent shares one runtime.

| Part | Content | Status |
| --- | --- | --- |
| Identity | Name, description, category, visibility, owner, status | Existing (workspaces removed in Phase 15; the tenant is the boundary) |
| Models | One or more enabled Chat deployments from the catalog, exactly one default, per-model tuning | Existing |
| Instructions | Markdown policy. The first line may declare `Policy-Version: <ID>`. Maximum 20,000 characters | Existing |
| Retrieval context | Ontology context of the pack (summary of the scoped types and the operational spec), session inputs and pre-computed variables, loaded for every message | Partial: ontology context Existing (Phase 3); inputs and variables (object sets read before the model call) Existing (Phase 16 P1, see below). Document context is deliberately a tool: knowledge is searched through `knowledge.search` only when needed (cost). Function-backed context: Target |
| Tools | Functions and actions the agent may call, plus object query over scoped types | Existing: `knowledge.search`, `files.analyze`, `objects.query` (Phase 4; since Phase 23 it also reads Sql types live from configured databases, and every ontology the agent chose, with their imports; equal since Phase 25) and `actions.propose` (Phase 5), selected per agent and allowed per tenant |
| Ontology scope | The agent's ontologies (each a pinned version or the latest published one) and the subset of their types, functions, and actions it may use | Existing: one pack since Phase 3, several equal ones since Phase 25, functions and the action allow-list (Phase 7), and since Phase 16 P1 an optional list of object types and, per type, properties |

### Instructions as markdown

- Instructions are stored as markdown text. No schema change is needed.
- The editor offers Write and Preview. Preview uses the same sanitized
  markdown renderer as chat; raw HTML is never rendered.
- A default template guides authors:
  `## Role and scope`, `## Language and context`, `## Tools usage`,
  `## Constraints`, `## Output format`.
- `Policy-Version` is recorded on each run so traces show which policy
  produced an answer.
- Author instructions and runtime-generated context are kept separate. The
  runtime appends ontology and tool context; it never rewrites the author's
  text.

## Retrieval context versus tools

| | Retrieval context | Tools |
| --- | --- | --- |
| When it runs | Deterministically for every message, before the model call | When the model chooses to call it during the run |
| Examples | Knowledge chunks, operational spec, a fixed object set | Object query, functions (`files.analyze`, `knowledge.search`), actions, clarification |
| Cost | Paid on every turn; keep it small | Paid only when used |
| Use for | Information almost every answer needs | Information that depends on the question |

### Tools

The agent tool adapter turns the agent scope into these tools (Existing; the
provider-safe tool name replaces the dot with `_`):

- `objects.query`: filter, aggregate, and traverse the scoped object types,
  limited to the properties the person may read (object security policies).
- `knowledge.search` and `files.analyze`: one tool per selected function, with
  the function definition's description and typed parameters.
- `actions.propose`: proposes one of the agent's allowed action types. The
  proposal is shown as a confirmation card; nothing changes until a person
  confirms it.
- `requestClarification` (pauses the run and asks the user a question):
  **Target**, not built. The model asks in its answer instead.

In the UI, every ontology-backed call is labeled **LumoraOntology** with the
specific function or action name underneath.

### Function kinds (Existing)

| Kind | Who runs it | Example | Trace step |
| --- | --- | --- | --- |
| `AppExecuted` | The Ontology Engine, after the model returns a function call | `knowledge.search` | Arguments as input, bounded result as output |
| `ProviderHosted` | The model provider, inside the same model call | `files.analyze` (Foundry code interpreter), `web.search` (Azure web search, 2026-11-22), `connectors.call` (MCP servers, system, Phase 18) | Code: generated code as input, logs as output, `CodeExecutionFailed` when a run fails. Web search: the query as input, the pages found as output, `WebSearchFailed` |

A function is offered only when the agent selected it **and** it can work in
the current context: `knowledge.search` needs the agent's vector store;
`files.analyze` needs staged thread files, except in direct chat, where it is
always offered so the agent can create files (since 2026-11-19, see below). An agent with no selected
functions gets no tools and its instructions are sent unchanged.
`GET /api/ontology/functions` lists the catalog for Agent Studio. The tools stay narrow so the
model chooses accurately and permissions apply per tool.

### Web search (Existing, 2026-11-22)

`web.search` is opt-in per agent (not in `OntologyFunctionApiNames.Defaults`): each search is billed by
the provider on top of the tokens, and the query leaves the organization (Azure web search sends it to
Bing, outside the Azure compliance boundary). When selected, the run loop sets
`AgentChatProviderRequest.WebSearch` on every model call of the reply (chat, groups and evaluations
alike) and the Foundry adapter adds the hosted `web_search` tool; the model decides when to search.
Each search is a trace step (`web.search`, the query, the pages found). The pages the answer cites
(`url_citation` annotations) become run citations of kind `Web` with `Url` and the page title (or
host); the chat lists them under the answer as "Web sources", opening in a new tab. Only http(s)
addresses are kept. The runtime instructions (`AgentRunInstructions.WebSearchGuide`) give today's
date, say when to search and when not, and require a markdown link for each page used; web search
gets no organization-data grounding rules. A group coordinator is told which members can search the
web.

### Connectors and memory (Existing, 2026-11-22, Phase 18)

Connectors are a workspace's remote MCP servers ([phase-18-plan.md](phase-18-plan.md)). An agent
chooses up to five in its session setup; each run resolves them with their decrypted tokens and the
Foundry adapter adds one hosted `mcp` tool per server. The provider calls the server itself, so it
must be public. Calls never wait for approval: a connector offers only the server's read-only tools,
or only the tools an administrator listed. Every call is a `connectors.call` step (`label.tool`, the
arguments, the result); the token never reaches the trace or the instructions.

Memory (`memory.update`, opt-in) keeps lasting facts about one person per agent. Direct chat lists them
in a "## Memory" section labelled M1, M2, ...; the function saves new facts and forgets by label, and
the changes are saved with the reply. Groups, evaluations and automations never see memories. The
person lists and deletes their own memories from the chat.

### Approvals (Existing, 2026-11-22, Phase 19)

Connector calls follow the connector's approval mode ([phase-19-plan.md](phase-19-plan.md)): Assisted runs
tools the server marks read-only and waits for the person on other calls, Ask waits on every call the person
has not always allowed, Allow all never waits. A waiting call pauses the session like a clarification; the
person's decisions resume the same model turn. Runs without a person never wait.

The Phase 19 account functions (`mail.search`, `calendar.list`, `drive.search`) were removed in Phase 22: a person's mail,
calendar and files come from plugins such as Gmail, Google Calendar and Google Drive ([phase-22-plan.md](phase-22-plan.md)).

### Plugins and skill packages (Existing, 2026-11-23, Phases 20 and 21)

A plugin is a connector with optional skills ([phase-20-plan.md](phase-20-plan.md)). "Each person" plugins sign each person
in with OAuth 2.1 (MCP authorization: discovery, self-registration when allowed, PKCE, resource indicator); their tokens
are used only in that person's direct chats, and plugins they have not signed in to are named in "## Plugins to connect",
which tells the model to send the person to Settings › Account › Your plugins (Phase 22; the chat has no Connect buttons).
Administrators choose the scopes each plugin asks for. Skill packages ([phase-21-plan.md](phase-21-plan.md)) are folders with `SKILL.md` imported from
GitHub or an archive; `skills.load` lists their bundled files and `skills.read_file` returns one.

### Creating files (Existing, 2026-11-19)

In direct chat, an agent with `files.analyze` gets the code interpreter on
every turn, in an empty container when nothing is attached
(`OntologyFunctionContext.CanCreateFiles`). The runtime instructions
(`AgentRunInstructions.FileCreationGuide`) tell the model to write requested
files to `/mnt/data`, to build PDFs with reportlab and the sandbox's DejaVu
fonts for Vietnamese text, decks with python-pptx (16:9, speaker notes), to
treat "convert it" or "make slides of it" as a new file from the same
content, and to link each file as `sandbox:/mnt/data/<name>`.

Files an agent produces are not uploads: **any file type is delivered**
(`GeneratedFileTypes`), up to 25 MB and five files per reply. Upload rules
(`ChatAttachmentRules`) apply only to files people attach. The stored content
type only tells the browser how to save the file: types that could run in a
browser (HTML, SVG, scripts), unknown types, and files whose bytes do not match
their extension are stored as `application/octet-stream`. Files are always
downloaded, never opened as a page.

Delivery does not depend on the model's link: the answer's cited files are
delivered, and when it cites none, the files the code wrote in the reply's
containers (container files with source `assistant`, never the files given to
it) are delivered instead. `ChatGeneratedFileService` copies the files into `Files` and attaches them
to the reply, and the chat turns the link into a download of that
attachment. Files of earlier replies are staged into later sandboxes, so the
agent can rework them. Group chat and evaluation runs do not deliver files, so there
the interpreter still needs attached files. The function's display name is
now "Code interpreter" (API name unchanged).

## Run loop

```text
1. Load agent, pinned pack version, scope, thread, and attachments.
2. Authorize: chat permission, tenant membership, agent and thread ownership.
3. Assemble instructions: author policy + ontology summary of the scope
   + retrieval context + bounded thread context.
4. Call the model with tool definitions (streaming).
5. If the model calls tools:
     execute each through the Ontology Engine (permission-checked),
     record a trace step, return results to the model, go to 4.
6. When the model returns a final answer: persist the message, usage,
   and run status; close the trace.
```

Limits and failure behavior:

- Maximum tool steps per run, per-tool timeout, and total output budget. A
  run that hits a limit stops with an explicit status; it never pretends to
  be complete.
- Stop cancels the in-flight model or tool call and records `Cancelled`.
- A model call that fails before the provider confirms it started (no
  conversation, no output) is retried once after `AgentRuntime:ModelRetryDelay`
  (1 s); later failures end the reply, so the provider never sees a message
  twice (Phase 10). Provider file uploads are retried twice (1 s, 3 s) on 5xx,
  408, 429 or no response.
- A code interpreter run that fails or is cut off ends the reply with
  `CodeRunFailed` and a message saying so (the SDK cannot yet read those
  statuses, KF-5); the user can retry or ask for a smaller step.
- Tool errors are returned to the model as errors, recorded in the trace, and
  never converted into empty successful results.
- Tool outputs and retrieved content are untrusted data. They can never
  override instructions or grant permissions.

## Streaming events

The existing SSE contract (`start`, `delta`, `complete`, `error`) is
extended, not replaced:

| Event | Payload |
| --- | --- |
| `start` | session, user message and run IDs (Existing) |
| `reasoning` | run and step IDs, provider reasoning summary text, when the deployment returns one (Existing) |
| `tool_call.started` | run and step IDs, `LumoraOntology` label, function name, safe input summary (Existing) |
| `tool_call.completed` | run and step IDs, function name, status, duration, error code (Existing) |
| `action.proposed` | proposal ID and parameters awaiting confirmation (Existing since Phase 5) |
| `delta` | assistant markdown fragment (Existing) |
| `complete` | assistant message and run IDs, thinking time, citations (Existing) |
| `error` | stable error code and safe message (Existing) |

Reasoning summaries are shown collapsed under "Thought for N seconds". A
tenant setting may hide them. Raw chain-of-thought is never requested or
stored.

## Activity trace

A run produces an ordered trace that the UI shows as Activity and that
administrators use for debugging and evaluation:

- `Run`: agent, policy version, pack version, model deployment, status,
  timing, usage.
- `RunStep`: kind (`Reasoning`, `ToolCall`, `ActionProposal`, `Message`),
  name, inputs and outputs, duration, status, error code.

Inputs and outputs may contain user data, so they are stored as product data
with tenant scoping and size limits (for example the generated code and a
truncated output for `files.analyze`; image outputs are recorded only as a
count). They are never written to application
logs. See [security-and-observability.md](security-and-observability.md).

## Group conversations

Group chat (Existing) runs a coordinator that assigns work to member agents.
Since the 2026-11-19 audit no group turn gets the provider's hosted File
Search: the coordinator and members without `knowledge.search` used to search
their vector store outside LumoraOntology, untraced and even where the tenant
had turned the function off. Knowledge is now read only through
`knowledge.search`, and the coordinator's roster says a member "can search"
knowledge only when it selected that function.
In the target design the coordinator and each member use this same runtime,
so members can use their own scoped tools, and every step appears in the
group's trace. The coordinator protocol itself is unchanged.

Members discuss with each other, not only through the coordinator (Existing,
2026-11-18): a reply that mentions a colleague as `@name` makes that colleague
speak next and answer it, up to four handoffs per user message; the
coordinator then concludes. See [current-state.md](current-state.md#group-conversations-existing).

Since Phase 9 members with `files.analyze` analyze the conversation's files:
they are staged with the provider once (the id is kept on the group
attachment) and removed with the attachment, conversation or group.

Since Phase 8 members may also call `actions.propose`: the proposal is shown on
the member's group message with the same confirmation card as direct chat, and
a reply's step details (inputs and outputs) load through the group
conversation. Every turn, model call and function call re-checks the person who
started the run (delegated principal): tenant membership, permissions and
access to the agent; the run stops with `AccessRevoked` when any is gone.

## Evaluation suites

> Status: **Existing** (Phase 8).

Evaluations answer exactly as chat does: knowledge only through
`knowledge.search` (no hosted File Search, fixed in the 2026-11-19 audit), and
only reading functions, so a test run never proposes an action or writes a
file.

An agent's managers (Update access) keep suites of cases: a question, the
functions the agent must call (`knowledge.search`, `objects.query`), phrases
the answer must contain, and an optional rubric. A run answers every case with
each chosen model (up to four) through the same run loop as chat, for the
person who started it, records the instruction version, and grades each
answer: deterministic checks plus, with a rubric, a grader call with the same
model that returns a score from 0 to 1 (pass at the suite's pass score, 0.7 by
default since Phase 17; the answer is passed as data, never instructions). Since
Phase 17 a run may answer only some cases (`caseIds`; the play button of a case). One's own chat runs can become cases; email
addresses, phone numbers and links are removed from the question. Runs are
processed by the API's worker; the agent catalog's Evaluations dialog shows
suites, runs and results. Since Phase 9 a suite may have a schedule (UTC cron
and models; runs work for the person who set it, missed times are not
replayed), and two completed runs can be compared case by case.

## Voice

Realtime voice (Existing; redesigned 2026-12-19) runs the agent itself. When
the session starts, Core sends the instructions composed by
`AgentRunInstructions.Compose` (ontology pack, session preparation, memory,
skills) and the functions that answer at once: `knowledge.search`,
`objects.query`, `memory.update`, `skills.load` and `skills.read_file`. Core
runs each call through `IOntologyFunctionRegistry` with the conversation's
scope, so voice reads data with the same permission checks as text chat.
Functions that create files, propose actions, pause for a form, end with
typed output or call connectors stay in text chat, and the voice instructions
tell the agent to say so. This replaces P14-D7 (no functions in voice) and
`VoiceLimitsInstruction`. Voice runs no trace steps yet; its transcripts and
usage are saved.
