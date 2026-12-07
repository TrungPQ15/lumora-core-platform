# LumoraOntology architecture

Lumora is being rebuilt from an agent chat application into an
ontology-centered AI agent platform. Agents and apps do not call data,
knowledge, or tools directly; they work through **LumoraOntology**, which
models what things are (semantic), what can be done (kinetic), and who may do
it (security).

This folder is the source of truth for that architecture in the backend. It
replaces the former `docs/ai-agent-architecture.md`.

## Status labels

Every statement in these documents carries one of these meanings:

- **Existing**: present in the current source tree and verifiable there.
- **Partial**: some of the behavior exists; the gap is stated.
- **Target**: the agreed direction. Not implemented. Never describe a Target
  item as working.

## Reading order

| Document | Content |
| --- | --- |
| [lumora-ontology.md](lumora-ontology.md) | System architecture, layers, ownership by repository, principles |
| [ontology-language.md](ontology-language.md) | Definitions: object, property, value, link, action, function, interface types; ontology packs |
| [ontology-engine.md](ontology-engine.md) | Runtime services: object reads, function execution, actions, writeback |
| [agent-runtime.md](agent-runtime.md) | Agent definition, run loop, tools versus retrieval context, streaming, trace |
| [data-and-files.md](data-and-files.md) | Data plane: files, uploads, blob layout, knowledge ingestion |
| [security-and-observability.md](security-and-observability.md) | Permissions for humans and agents, approvals, audit, trace, usage |
| [current-state.md](current-state.md) | What exists today and the gap to the target |
| [roadmap.md](roadmap.md) | Delivery phases |
| [phase-1-plan.md](phase-1-plan.md) | Working tracker for Phase 1, checked as tasks are verified |
| [phase-2-plan.md](phase-2-plan.md) | Working tracker for Phase 2 (`files.analyze`, function selector) |
| [phase-3-plan.md](phase-3-plan.md) | Working tracker for Phase 3 (Ontology Language, packs, workspaces) |
| `phase-4-plan.md` … `phase-15-plan.md` | Trackers for the later phases (engine reads, actions, files, hardening, security policies, automations, parity with the earlier product, settings, removal of workspaces); see [roadmap.md](roadmap.md) |
| [phase-16-plan.md](phase-16-plan.md) | Proposed: agent sessions following Palantir's Agent Stack (inputs and variables, waiting and resuming, typed output, versions, automation effect, sessions view) |
| [phase-25-plan.md](phase-25-plan.md) | Working tracker for Phase 25 (an agent's ontologies are equal) |
| [todo.md](todo.md), [known-failures.md](known-failures.md) | Open work and known failures |
| [examples/](examples/estimates-demo.ontology.json) | Example pack `Estimates_Demo` in the `lumora.ontology/v1` format, with a mapping file |

## Glossary

| Term | Meaning |
| --- | --- |
| LumoraOntology | The whole system: Language, Engine, and Toolchain across Data, Logic, Action, and Security. Every agent goes through it. It is not selected per agent. |
| Ontology Language | The definitions: object types, properties, value types, link types, action types, functions, interfaces. |
| Ontology Engine | The services that execute the Language: query objects, run functions, apply actions, enforce permissions. |
| Ontology Toolchain | Ways to use the ontology as a backend: REST API, agent tool adapter, import/export, builder UI. |
| Ontology pack | A named, versioned bundle of definitions authored for one use case (for example `Estimates_Demo`). An agent may select one pack as its scope. |
| Agent scope | What one agent may use: its ontology pack, object types, functions, actions, and knowledge. |
| Function | Read-only logic with typed inputs and outputs (for example file analysis or knowledge search). |
| Action | The only governed way to change data (writeback). Parameters, rules, validation, permission, and log. |
| Retrieval context | Context the runtime loads deterministically for every message. |
| Tool | A capability the model chooses to call during a run (object query, function, action, clarification). |
| Activity trace | The ordered record of a run: reasoning summaries, tool calls, inputs, outputs, durations, and errors. |
| Tenant | The only resource and permission boundary since Phase 15 (workspaces, Phase 3–14, were removed). Within it, each ontology carries its own owner and shares, playing the part of a Palantir project. |

## Reference material

The design follows the Palantir architecture center and Foundry ontology
documentation. Use these public pages when a concept needs clarification:

- [The Ontology system](https://www.palantir.com/docs/foundry/architecture-center/ontology-system/)
- [AIP architecture](https://www.palantir.com/docs/foundry/architecture-center/aip-architecture/)
- [AIP, Foundry, and Apollo](https://www.palantir.com/docs/foundry/architecture-center/platforms/)
- [Multimodal Data Plane](https://www.palantir.com/docs/foundry/architecture-center/multimodal-data-plane/)
- [Ontology core concepts](https://www.palantir.com/docs/foundry/ontology/core-concepts/)
- [Action types](https://www.palantir.com/docs/foundry/action-types/overview/)
- [Functions](https://www.palantir.com/docs/foundry/functions/overview/)
- [Ontology permissions](https://www.palantir.com/docs/foundry/object-permissioning/ontology-permissions/)
- [Chatbot tools](https://www.palantir.com/docs/foundry/chatbot-studio/tools/) and
  [retrieval context](https://www.palantir.com/docs/foundry/chatbot-studio/retrieval-context/)
  (Agent Studio was renamed Chatbot Studio)
- [Boardroom](https://www.palantir.com/docs/foundry/boardroom/overview/) (agent teams with a
  director, skills and templates) and [AIP skills](https://www.palantir.com/docs/foundry/ai-fde/aip-skills/)
- [LLM-provider compatible APIs](https://www.palantir.com/docs/foundry/aip/llm-provider-compatible-apis/)
  (session affinity for prompt caching) and
  [LLM capacity management](https://www.palantir.com/docs/foundry/aip/llm-capacity-management/)
- [Ontology design best practices](https://www.palantir.com/docs/foundry/ontology/ontology-best-practices/)
  and [validation](https://www.palantir.com/docs/foundry/ontology/ontology-design-validation/)
- [The Agent Stack](https://www.palantir.com/docs/foundry/aip/agent-stack/),
  [Agent Builder concepts](https://www.palantir.com/docs/foundry/agent-builder/core-concepts/) and
  [Agent Manager](https://www.palantir.com/docs/foundry/agent-manager/overview/): sessions, typed context
  items, events and states (Palantir's newer agent model)
- [Object and property security policies](https://www.palantir.com/docs/foundry/object-permissioning/object-security-policies/)
- [AIP Evals](https://www.palantir.com/docs/foundry/aip-evals/overview/) and
  [evaluations with Ontology edits](https://www.palantir.com/docs/foundry/aip-evals/ontology-edits/)

Lumora adopts the concepts, not Palantir's products or names. Where Lumora
deliberately differs, the relevant document says so.
