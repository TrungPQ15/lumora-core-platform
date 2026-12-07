# LumoraOntology system architecture

> Status: the layers, the matrix and the principles below are **Existing**
> (Phases 1–14) except where noted: Language, Engine and Toolchain across
> Data, Logic, Action and Security run in source, and agents read and write
> only through ontology functions. Not built: an Agent Studio separate from the
> agent editor, writes to external systems other than signed webhooks, and
> reading the tables an uploaded R2RML mapping names. See
> [current-state.md](current-state.md).

## Why an ontology, not a chatbot

A chat application connects a model to a few tools. Each new capability is
another tool beside the others, the model guesses what data means, and writes
go wherever a tool happens to send them.

LumoraOntology puts one layer between agents and everything else. That layer
describes the business world as objects and links (semantic), exposes logic
and governed changes (kinetic), and applies the same security to humans and
agents. Apps and agents read and write only through it.

## Layers

```text
 Apps and agents     LumoraChat · Group chat · Agent Studio · Ontology builder
                     Object views · Activity trace viewer · Automations (later)
        ↓ read  ↑ write
 Agent runtime       instructions assembly · model call · tool loop ·
                     streaming · trace
        ↓  every data access and every change goes through the ontology
 LumoraOntology      Language  · Engine  · Toolchain
                     ├─ Semantic: object types, properties, value types, link types
                     └─ Kinetic : functions (read logic), actions (governed writes)
        ↓ indexed  ↑ writeback
 Services            Data services   : files/Blob, PostgreSQL, search indexes, ingestion
                     Logic services  : model deployments, code sandbox, domain logic
                     Workflow services: Service Bus, Functions workers, schedules
 Security and governance   identity, tenant/workspace roles, object and action
                           permissions, approvals, audit
 Delivery and operations   CI, configuration, deployment, observability
```

Security appears twice on purpose. It is a column of the ontology itself
(who may see an object type, its objects, or run an action) and it is also a
platform layer (identity, tenancy, secrets). Observability, storage, and
compute likewise cut across every layer.

### South and north of the ontology

- **South** turns raw data into ontology data: upload, parse, extract,
  chunk, embed, index, map to object types. It runs in workers and is
  idempotent.
- **North** serves ontology data to people and agents: object queries,
  functions, actions, and the apps built on them. It runs in the API and the
  agent runtime.

Keep the directions separate. A north-side request never triggers
unbounded south-side processing inline.

## The ontology matrix

LumoraOntology is the intersection of three components and four concerns.

| | Data | Logic | Action | Security |
| --- | --- | --- | --- | --- |
| **Language** (definitions) | Object types, properties, value types, link types, interfaces | Function definitions: typed inputs/outputs bound to a registered implementation | Action types: parameters, rules, submission criteria, side effects | Permissions on types, object security policies |
| **Engine** (runtime) | Object read service: filter, aggregate, traverse links over backing sources | Function executor: registered .NET logic, model calls, sandboxed code | Action service: validate, authorize, apply edits in one transaction, side effects, action log | Permission evaluation for humans and agents at interaction time |
| **Toolchain** (use as a backend) | REST API, import/export, versioning | Function registry | Action registry | Workspace roles, approvals UI |

Details: [ontology-language.md](ontology-language.md),
[ontology-engine.md](ontology-engine.md),
[security-and-observability.md](security-and-observability.md).

## Agents on top of the ontology

An agent is configured, not coded. It combines a model, markdown instructions
(policy), retrieval context, tools, and a scope. The runtime is shared by all
agents. See [agent-runtime.md](agent-runtime.md).

Agents operate on the same foundation as humans:

- They use the same actions humans use from the UI. There is no separate
  agent-only write path.
- They act with the invoking user's permissions, never more.
- Every call is recorded in the activity trace.

## Ownership by repository

| Repository | Owns |
| --- | --- |
| `lumora-language` | Ontology Language persistence, Ontology Engine, action service, agent runtime orchestration, tenant/workspace authorization, files and ingestion workflow, trace and usage persistence, REST API |
| `lumora-ai-platform` | Provider-neutral ports and Foundry adapters only: model turns with tool calls, streaming events, code sandbox port, file staging to providers. No tenant, permission, or ontology state |
| `lumora-ai-appkit` | TypeScript SDK, React hooks, and reusable UI for agents, runs, traces, files, and ontology definitions |
| `lumora-language-web` | Product apps: chat, group chat, Agent Studio, ontology builder, object views, trace viewer |
| `lumora-ui` | Generic primitives required by those apps (markdown editor, activity timeline, code/output panels) |
| `lumora-identity-platform` | Generic identity, permission evaluation, and current-user contracts |
| `lumora-identity-appkit` | Session and current-principal plumbing for hosts |

Each repository documents its own part in `docs/lumora-ontology.md`.

## Design principles

1. **One gateway.** Agents and apps reach data, knowledge, and logic through
   LumoraOntology. A new capability is registered as a function or action,
   not wired into the runtime beside it.
2. **Writes are actions.** Functions read. Every change to data is an action
   with parameters, validation, permission, and a log entry. Writes that
   need human confirmation say so in the action definition.
3. **Definitions are data; implementations are code.** Users author types,
   packs, and mappings. Function and action implementations are registered in
   code and reviewed; users never upload executable logic into the API
   process.
4. **Schema access is not data access.** Seeing an object type does not grant
   access to its objects.
5. **Grounded answers only.** The agent must not state object values, numbers,
   dates, statuses, or file contents unless a tool, retrieval result, or
   function returned them in this run.
6. **Bounded context.** Agents receive only their scope's types, only the
   properties they need, and bounded results. Never dump a whole ontology or
   dataset into a prompt.
7. **Everything traced.** Each tool call and action is recorded with safe
   identifiers, timing, and outcome. Trace is product data; it is distinct
   from technical logs and from audit.
8. **Versioned definitions.** A running agent uses a fixed version of its
   pack. Editing a pack never silently changes agent behavior.
