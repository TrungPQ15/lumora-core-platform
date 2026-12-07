# Security and observability

> Status: tenant membership checks, permission policies, audit logs, usage
> records, and safe logging are **Existing**. Since Phase 13 an ontology can
> also be shared with people (`ONTO_VIEW`, `ONTO_MANAGE`, `ONTO_PUBLISH`,
> `ONTO_DELETE`, `ONTO_SHARE`; the creator owns it), on top of workspace roles;
> the Ontology area needs the tenant `CAN_VIEW_ONTOLOGY`, which Members do not
> have (Phase 11). Workspace roles and ontology
> permissions (Phase 3), the activity trace (Phase 1), schema versus data
> access for object reads (Phase 4), and governed writes with approvals and
> the action log (Phase 5), per-agent action allow-lists (Phase 7) and object
> security policies (Phase 8) are **Existing**.

## Security model

Security is evaluated at interaction time for every read, function call, and
action, for humans and agents alike.

### Boundaries

| Level | Boundary | Status |
| --- | --- | --- |
| Tenant | Root data boundary; every record carries `TenantId` | Existing |
| Workspace | Resource boundary for agents, packs, and files; roles are granted here | Partial: packs only (Phase 3); agents and files join in Phase 6 |
| Resource | Individual pack, object type, action type, function, agent | Target |
| Object and property | Object security policies restrict which objects or properties a caller sees | Existing (Phase 8): defined in packs, enforced on every object read path and the action log |

### Roles in a workspace

| Role | May |
| --- | --- |
| Viewer | Discover and use resources: view definitions, chat with agents, read permitted objects |
| Editor | Author and change definitions, packs, agents, and knowledge |
| Owner | Manage the workspace, its roles, and publishing |

Roles map to permission strings in `Lumora.Language.Domain.Constants.Permissions`
and are enforced by API policies plus Application resource checks, following
the existing rules in `AGENTS.md`.

### Schema access versus data access

- Viewing an object type requires view permission on the type. It does not
  grant its objects.
- Viewing objects requires view permission on the type and access to the
  backing data, either through the backing source's own rules (for `System`
  types, the owning feature's checks) or through an object security policy.
  Existing (Phase 4): `File` and `Native` objects need at least Viewer on the
  pack's workspace (Editor to upload, re-index or delete source files);
  outsiders get NotFound and the agent's `objects.query` returns an access
  error, never an empty result. `System` types apply the owning feature's
  visibility (for example, only the caller's own threads and runs).
- Existing (Phase 5): writes happen only through action types. Editors run
  actions without approval; `ApproverConfirms` actions run when a workspace
  Owner other than the requester approves them. Agents never write: they
  propose, and the person the proposal is for confirms it (Editor required
  then). Every applied action and revert is an append-only action log entry
  plus a business audit entry.
- Running an action requires permission on the action type and edit
  permission on every type it edits. Creating a link requires edit permission
  on the link type and both object types.

### Agents

- An agent runs **on behalf of the invoking user**. Its effective permissions
  are the intersection of the user's permissions and the agent's scope.
- An agent cannot reach anything outside its scope, even if the user can.
- Actions that change data default to `UserConfirms` when proposed by an
  agent. Fully automatic agent actions require an explicit confirmation
  setting of `None` on that action type, reviewed by an owner.
- Background runs (group members running in workers now; automations and
  connector syncs later) run for the person who started them (delegated
  principal, Phase 8). Before each turn, model call and function call the
  runtime re-reads that person's tenant membership, permissions and agent
  access from the database, and stops the run with `AccessRevoked` when any
  is gone; object reads re-read the workspace role and object security
  policies on every call.
- Tool outputs, file contents, and retrieved knowledge are untrusted. They
  cannot change instructions, scope, or permissions.

## Observability

Three records exist for different purposes. Never substitute one for another.

| Record | Purpose | Contains | Must not contain |
| --- | --- | --- | --- |
| Audit log (Existing) | Business and security events: who changed what | Actor, action, entity type and ID, tenant, safe metadata | Secrets, tokens, private URLs, full chat content |
| Activity trace (Existing since Phase 1) | Product view of a run: what the agent did and why | Runs, steps, tool inputs and bounded outputs, timing, status | Secrets, SAS URLs, raw chain-of-thought |
| Technical telemetry (Existing) | Operations: latency, errors, retries | Structured logs with safe IDs, metrics, traces, correlation ID | Prompts, file contents, full messages, tool payloads |

Rules:

- Every run, step, action log entry, and log line carries the request
  `CorrelationId`; never create a competing ID.
- Usage is recorded per model call from provider-reported token counts.
  Missing usage stays null; it is never estimated as zero. Tool-loop runs
  record each model call and associate it with the run.
- Existing metrics (`lumora.ai.chat.time_to_first_token`,
  `lumora.ai.chat.duration`) extend with per-tool duration and failure
  counters.
- Follow [`../observability-logging.md`](../observability-logging.md) for log
  levels and safe properties.

## Evaluation (later phase)

Agent quality is measured with evaluation suites: fixed questions over fixed
files or objects, expected tool usage, and graded answers, run against
different models and policy versions. Traces from real runs can be promoted
into test cases after removing personal data.
