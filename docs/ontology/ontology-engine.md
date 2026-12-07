# Ontology Engine

> Status: **Partial**. The object read service, the function executor
> (`knowledge.search`, `files.analyze`, `objects.query`, `actions.propose`),
> indexing of `File` sources, and the action service with writeback, approval,
> the action log and revert exist (Phases 1–5). Phase 8 added object
> security policies on every read path, function-backed rules (four registered
> rule functions), and side effects after commit through automations (outbox
> rows in `OntologyAutomationRuns`, retried up to 5 times: actions,
> notifications, signed webhooks). `Sql` bindings from an uploaded R2RML
> mapping are not read (Phase 12, as in the earlier product). See
> [current-state.md](current-state.md).

The Engine executes the [Ontology Language](ontology-language.md). It has
four services. Each one enforces permissions itself; callers (API
controllers, the agent runtime, workers) never bypass them.

```text
            REST API (apps)        Agent tool adapter (runtime)
                    \                 /
   ┌────────────────────────────────────────────────────┐
   │ Object read service │ Function executor │ Action service │
   │                Permission evaluation                       │
   └────────────────────────────────────────────────────┘
       backing-source adapters · function implementations · ontology object store
```

## Object read service

Reads objects of a type through its backing-source adapter.

Operations:

- `get` by primary key;
- `query` with filters on properties, sorting, keyset paging, and a property
  projection;
- `aggregate`: count, sum, min, max, average, group by;
- `traverse` a link side from one object or an object set.

Rules:

- Every operation is scoped to tenant, workspace, the caller's permissions,
  and, for agents, the agent scope.
- Results are bounded: maximum page size, maximum traversal depth, and a
  maximum serialized size for agent results. A truncated result says so.
- Adapters translate to efficient queries (EF Core for `System` and `Native`
  sources; parsed file tables for `File` sources). They never load a whole
  table into memory to filter it.

## Function executor

Runs a function definition by resolving its `ImplementationKey` in the
**function registry**.

| Implementation kind | Example | Runs in |
| --- | --- | --- |
| Registered .NET function | object summaries, domain calculations, `obr_portal.search` | API process, scoped service |
| Model-backed function | classification or extraction with a model deployment | API process through `lumora-ai-platform` |
| Knowledge search | `knowledge.search` over the agent's knowledge index | Provider File Search today; replaceable |
| Sandboxed code | `files.analyze`: model-written Python over staged files | Isolated sandbox provider, never the API process |

Rules:

- Inputs are validated against the definition before execution.
- Each call has a timeout, cancellation, and an output size limit.
- Functions are read-only. An implementation that needs to change data is
  only reachable through a function-backed action.
- Sandboxed code receives only the files the caller may read, staged for that
  run. It has no network access unless an explicit, reviewed policy allows it.
- Outputs record their provenance (which objects, files, or knowledge chunks
  were used) so answers can cite them.

## Action service

Applies an action type as one transaction:

1. Resolve the action type version and validate parameters.
2. Authorize by workspace role: Editor runs `None` and `UserConfirms`
   actions; a Viewer may request an `ApproverConfirms` action, which runs when
   a workspace Owner other than the requester approves it. Action types carry
   no permission list of their own (Target); agents are narrowed by their
   action allow-list.
3. Evaluate submission criteria against parameters and current objects.
4. If confirmation is required and not yet given, return a pending proposal
   instead of applying it.
5. Apply the rules (or the function-computed edits) in one database
   transaction with optimistic concurrency.
6. Write the action log entry in the same transaction.
7. After commit, run side effects (notifications, webhooks, jobs) through the
   outbox. Side-effect failures are recorded and retried; they never roll
   back the committed edit.

The action log records: action type and version, caller (user, and agent when
an agent proposed it), parameters (sanitized), affected object identifiers,
outcome, confirmation, timestamps, correlation ID, and run ID. It is append
only.

## Indexing and writeback

- **Indexing (south):** workers keep derived structures current: parsed file
  tables, knowledge indexes, and, when needed, search projections of native
  objects. Indexing is idempotent and keyed by tenant, source, version, and
  chunk.
- **Writeback (north to source):** actions on `System` sources call the owning
  Lumora application service so existing business rules still apply. Actions
  on `Native` sources edit the ontology object store. Writeback to external
  systems happens only through action side effects.

## Engine API surface

The same services are exposed two ways:

- **REST API** for apps: definitions, packs, objects, functions, actions,
  action log. Controllers stay thin and call the services.
- **Agent tool adapter** for the runtime: offers the agent's selected
  functions as tools (`knowledge.search`, `files.analyze`, `objects.query`,
  `actions.propose`) and routes tool calls back into the services. Agents
  never apply actions; they propose and the user confirms. A clarification
  tool remains **Target**. See
  [agent-runtime.md](agent-runtime.md#tools).

## Placement in the solution

Follow the existing feature-first layout. A new `Ontology` feature contains:

- Domain: definition entities, enums, repository interfaces;
- Application: definition commands and queries, the three engine services,
  registries, validators;
- Infrastructure: EF configurations, backing-source adapters, ontology object
  store, sandbox and provider adapters;
- API: controllers using `ApiRoutes` constants and permission policies.

Provider-neutral contracts that are not Lumora-specific (tool-call turns,
sandbox execution) belong in `lumora-ai-platform`.
