# Ontology Language

> Status: **Partial**. Packs, versions, every definition kind,
> validation, publish, and JSON import and export exist (Phase 3); agents
> select a pack. Definitions are stored per version in `OntologyDefinitions`
> (kind and API name columns, typed body). Phase 8 added object security
> policies, interfaces, function-backed rules, many-to-many link edits,
> `External` sources and automations. Shared properties (outside interfaces)
> remain **Target**. Example: [`examples/estimates-demo.ontology.json`](examples/estimates-demo.ontology.json).

The Language is the set of definitions that describe the business world. It
is data, stored in PostgreSQL, versioned, and permissioned. It never contains
executable code.

## Uploaded model files (Phase 12–13)

Ontologies are built from an uploaded OWL/Turtle model and an R2RML mapping,
as in the user's earlier product. The conversion (`OntologyTurtleConverter`)
maps `owl:Class` to object types, `owl:DatatypeProperty` (range `xsd:*`) to
properties, `owl:ObjectProperty` (domain points at range) to link types, SKOS
concept schemes to value types with allowed codes, labels and comments per
language to display names, `source`/`unit` annotations to the property, and
R2RML TriplesMaps to `Sql` bindings (queries, key columns, column → property,
foreign keys from object templates). API names keep the model's spelling
(`^[A-Za-z][A-Za-z0-9_]{0,99}$`: `BikeModel`, `frame_size`; a link is
`{Type}_{property}`). Everything below is the stored form those files become;
the `lumora.ontology/v1` JSON format remains the export and internal format.

## Semantic definitions

### Object type

The schema of a real-world entity or event. An **object** is one instance; an
**object set** is a collection of instances.

| Field | Meaning |
| --- | --- |
| `ApiName` | Stable code identifier (`estimateProject`). Unique per pack version. |
| `DisplayName`, `PluralDisplayName` | Shown to users (`Project`, `Projects`). |
| `Description` | Shown to users and given to agents as semantic context. |
| `Icon` | Visual identifier in apps. |
| `PrimaryKeyProperty` | Property that uniquely identifies an object. |
| `TitleProperty` | Property used as the object's display title. |
| `Groups` | Labels for organizing types. A type may belong to several groups. |
| `Visibility` | `Prominent`, `Normal` (default), or `Hidden`. Hidden types are not shown in apps. |
| `Status` | `Experimental` (default for new types), `Active`, or `Deprecated`. |
| `BackingSource` | Where objects come from. See [Datasource binding](#datasource-binding). |
| `WritebackEnabled` | Whether actions may edit objects of this type. |
| `Security` | Optional object security policy. See [Object security policy](#object-security-policy). |

### Object security policy

> Status: **Existing** (Phase 8, P1.1 and P1.2). Defined, validated, imported
> and exported with the pack; enforced on every object read path and on the
> action log. See [phase-8-plan.md](phase-8-plan.md).

Decides which objects and properties of a type each caller sees. Without a
policy, every workspace Viewer sees every object and property. The policy is
part of the pack version and takes effect when the version is published, so
only a workspace Owner can put a change into force.

```json
"security": {
  "rows": [
    { "property": "status", "operator": "NotEquals", "value": "Cancelled" },
    { "property": "estimatorEmail", "operator": "Equals", "value": "$user.email" }
  ],
  "allRowsRoles": ["Owner"],
  "restrictedProperties": [
    { "properties": ["contractValue"], "visibleTo": ["Editor", "Owner"] }
  ]
}
```

| Field | Meaning |
| --- | --- |
| `rows` | Up to 10 conditions; a caller sees an object only when every condition holds. Conditions use the `objects.query` filter operators and value rules, so they are applied in SQL. |
| `allRowsRoles` | Workspace roles that see every object regardless of `rows`. |
| `restrictedProperties` | Up to 20 groups; each group's properties are removed for callers whose workspace role is not in `visibleTo`. A property appears in at most one group. The primary key and the title property cannot be restricted. |

A condition value may name the caller: `$user.id` (the user id) or
`$user.email` (the account email, compared exactly), alone or as an element
of an `In` list. Caller values need a text property and `Equals`,
`NotEquals`, `In` or `Contains`. A caller without the value (no email) sees
no object through that condition.

Enforcement: row conditions become filters on every read (object browser,
single reads, `objects.query` and its citations, links, action parameter
lookups), applied in SQL for stored objects; a hidden object reads as not
found. Restricted properties are removed from results and from action log
snapshots, and a request that filters, sorts, aggregates, groups or asks for
one is refused (403), since each would reveal its values. The caller's
workspace role and email are read from the database on every read, so a
changed role applies at once.

### Property

A characteristic of an object type: `ApiName`, `DisplayName`, `Description`,
`BaseType` or `ValueType`, `IsRequired`, `IsArray`, and `Visibility`. A
**shared property** may be reused by several object types to keep meaning and
validation consistent.

Base types: `String`, `Integer`, `Long`, `Decimal`, `Boolean`, `Date`,
`Timestamp`, `Json`, `FileReference`, `ObjectReference`.

### Value type

A semantic wrapper around a base type that defines meaning and validation
once: for example `EmailAddress` (string with a pattern), `CefrLevel`
(string from `A1`–`C2`), `Currency` (decimal with scale). A value type has a
base type, constraints (pattern, range, enumeration, length), and metadata.
Value types are versioned; a breaking change creates a new version and
existing properties keep the version they reference.

### Link type

The schema of a relationship between two object types. A **link** is one
instance.

- A link type is bidirectional. Each side has its own `ApiName` and display
  name (`project.offices` and `office.projects`). Do not define a reverse
  link type.
- Cardinality: `OneToOne`, `OneToMany`, or `ManyToMany`. Many-to-many links
  need their own backing source (a join table or mapping).
- Several link types may connect the same two object types if their side
  names differ. Self-links are allowed (`employee.manager` and
  `employee.directReports`).
- Links never cross ontology packs. Shared concepts belong in a shared pack.

### Interface

> Status: **Existing** (Phase 8).

A shape several object types share. An interface lists properties (API name,
display name, base type or value type, required, list); an object type names
the interfaces it implements in `implements` and must carry every interface
property under the same API name with the same type (and required where the
interface requires it). Interfaces have no objects and no backing source; an
interface and an object type cannot share a name.

```json
"interfaces": [{ "apiName": "named", "displayName": "Named thing",
                 "properties": [{ "apiName": "name", "displayName": "Name", "baseType": "String" }] }],
"objectTypes": [{ "apiName": "estimator", "implements": ["named"], ... }]
```

- `objects.query` with an interface as `objectType` reads every implementing
  type (each with its own security policy), returns rows tagged with their
  `objectType`, and accepts only interface properties in filters, sorts,
  aggregates and projections. It has no pages and no link traversal, and
  `Average` is not offered across types.
- An action parameter may name an interface: the key is looked up in every
  implementing type (a key found in two types is refused as ambiguous). A
  `ModifyObject` rule on an interface may set only interface properties, and
  every implementing type must allow the edit.
- The runtime context tells agents which interfaces exist and who implements
  them.

## Kinetic definitions

### Function definition

Typed logic with inputs and an output. A definition declares:

- `ApiName` in the form `namespace.name` (`knowledge.search`,
  `files.analyze`, `obr_portal.search`), `DisplayName`, `Description` (also given to agents as the tool
  description);
- input parameters and output, typed with base types, value types, objects,
  or object sets;
- `ImplementationKey`: the registered code that executes it (see
  [ontology-engine.md](ontology-engine.md#function-executor));
- `Version`; a published version is immutable.

Functions read and compute. They never change data. Logic that must change
data is exposed through a function-backed action.

Registered functions (Existing): `files.analyze` (sandboxed code over
attached files), `knowledge.search` (agent knowledge index), `objects.query`
and `actions.propose`; rule functions `objects.increment`, `objects.copy`,
`objects.multiply` and `objects.stamp`. Functions such as `web.search` or
domain searches are **Target** examples, not registered.

### Action type

The definition of one transaction that changes objects, property values, and
links:

| Part | Meaning |
| --- | --- |
| Parameters | Typed inputs the user or agent provides, with defaults and allowed values. |
| Rules | The edits: create object, modify object, delete object, add link, remove link, or call a function that computes edits (function-backed action). |
| Submission criteria | Conditions that must hold before the action may run, evaluated on parameters and current objects. Failures return a clear reason. |
| Permissions | Who may run the action: workspace roles (Editor runs; a Viewer requests `ApproverConfirms` actions, an Owner approves). A permission list per action type is **Target**. |
| Confirmation | `None`, `UserConfirms`, or `ApproverConfirms`. Agents may only propose actions that require confirmation. |
| Side effects | After commit: notifications, webhooks to systems of action, follow-up jobs. Side effects never run if the transaction fails. |
| Revertible | Whether the engine records enough to undo the action. |

Rules name what they act on with parameter references (Phase 5):

- `values` maps a property to a literal, to `"$parameter"` (an object
  parameter gives its primary key), or to `"$today"` / `"$now"`. Literals are
  checked against the property's type and value type when the version is
  validated.
- `object` names the object parameter a `ModifyObject` or `DeleteObject` rule
  acts on (optional when exactly one parameter has the rule's type).
- `from` and `to` name the object parameters an `AddLink` or `RemoveLink` rule
  connects (source and target side). On a one-to-one or one-to-many link the
  edit sets or clears the foreign key on the target object. On a many-to-many
  link (Phase 8) `AddLink` creates a join object pairing the two keys (refused
  when the pair exists) and `RemoveLink` deletes the pair's join objects; the
  join type must be `Native` and writable.
- `CallFunction` (Phase 8) runs a registered rule function on the object
  parameter named in `object`. The rule names a pack function whose
  `implementationKey` is a rule function, and passes its arguments in
  `values` (a literal, `"$parameter"`, `"$today"` or `"$now"`). Rule functions
  are pure and return the properties to set, so their edits are previewed,
  logged and reverted like any other: `objects.increment` (`property`, `by`),
  `objects.copy` (`from`, `to`), and since Phase 9 `objects.multiply`
  (`property`, `by`) and `objects.stamp` (`property`: a Date or Timestamp set to
  now, UTC). They compute from the stored object, never
  from the caller's restricted view.
- Submission criteria test a parameter, or a property of the object an object
  parameter names (`project.status`).
- Publishing refuses rules that cannot run: a type without `writebackEnabled`
  or without a binding, primary key changes, creating or deleting rows of a
  `File` type, `System` edits without a registered writer (Phase 5 registers
  `threads`: rename the title), and `External` types (change those in the
  external system, for example with a webhook automation).

Every executed action writes an action log entry. See
[ontology-engine.md](ontology-engine.md#action-service).

## Datasource binding

A binding states where objects and links of a type come from and how source
fields map to properties.

| Backing source kind | Example | Writeback |
| --- | --- | --- |
| `System` | An existing Lumora table exposed through a registered adapter (agents, threads, messages, files, learning progress) | Through actions that call the owning application service |
| `Native` | Objects stored by the ontology engine itself for user-defined types | Through actions on the ontology object store |
| `File` | Rows extracted from an uploaded file (for example sheets of an Excel workbook) | Modify only, when the type has `writebackEnabled`: edits are kept as a patch over the file's rows and re-applied after every re-index (Phase 5). Rows are created or deleted by changing the file |
| `External` (Phase 8) | Records read from a tenant connector (a registered REST service): `source` names the connector, `path` the resource under its base URL (GET, JSON), `recordsField` the array of records (default: the response itself, or `items`, `data`, `value`, `records`, `results`). Nested fields map as `a.b`. Paged APIs (Phase 9): `nextField` names the field holding the next page, an absolute URL on the same host or a cursor sent as `cursorParameter` (at most 100 pages). Synced after each publish, on request and every hour; every object of the type is replaced in one transaction | Read-only; changes go out through webhook automations |

The **mapping** part of a binding lists `sourceField → property`, value
transforms, and the primary-key mapping. For `File` sources it also names the
sheet, table, or section and the header row.

## Automations

> Status: **Existing** (Phase 8).

An automation is a pack definition with a trigger and an effect, run by the
API's worker for the person who published the version (re-checked before
every run: tenant membership, permissions, Editor on the workspace).

```json
"automations": [{
  "apiName": "submittedHook", "displayName": "Submitted hook",
  "trigger": { "kind": "ActionApplied", "actionType": "submitEstimate" },
  "effect": { "kind": "Webhook", "webhook": "erpOrders" }
}]
```

| Trigger | Fires when |
| --- | --- |
| `Schedule` | A UTC cron time (`"0 8 * * 1"`; at most every 5 minutes). Missed times are not replayed: only the latest due time runs |
| `ObjectChanged` | An action creates, modifies or deletes an object of `objectType` (optionally limited to `operations`), and the object afterwards satisfies `conditions` (`objects.query` filters without caller values) |
| `ActionApplied` | An action of `actionType` is applied |

| Effect | Does |
| --- | --- |
| `RunAction` | Applies `actionType` with `parameters` (a literal, `"$object"`, `"$object.property"`, `"$today"`, `"$now"`). Only actions with confirmation `None` |
| `Notify` | Sends `message` (`{object}` is the object's title) to the workspace members whose role is in `notifyRoles` |
| `Webhook` | POSTs a JSON event to the tenant webhook named `webhook`, signed `X-Lumora-Signature: t={timestamp},v1={hex HMAC-SHA256 of "{timestamp}.{body}"}`. Retried with backoff up to 5 attempts |

Event triggers are written in the same transaction as the action (an outbox).
Automations that run actions can start others, up to a chain depth of 3.
`enabled: false` pauses an automation without removing it. The pack's
Automations tab shows the run log; workspace Owners can run a scheduled
automation now.

Webhooks and connectors are tenant integrations (Ontology page →
Integrations, settings permissions): an allow-list of hosts (HTTPS, HTTP only
for loopback), webhooks with a signing secret shown once, and connectors whose
credential is a configuration key (Key Vault), never a value. Removing a host
stops its webhooks and connectors at once; redirects are never followed.
Since Phase 9 a connector can use OAuth 2.0 client credentials (credential
header `OAuth2`, reference naming a configuration section with `TokenUrl`,
`ClientId`, `ClientSecret` and optional `Scope`; the token URL must be on the
allow-list, tokens are cached until shortly before they expire), a webhook's
signing secret can be rotated (shown once), and a run that ends `Failed`
notifies the workspace Owners.

## Ontology packs

An ontology pack is a named, versioned bundle of definitions authored for one
use case, for example `Estimates_Demo` for estimate management. A pack
contains:

- object types, properties, value types, and link types;
- action types and function definitions (references to registered
  implementations);
- datasource bindings and mappings;
- an optional **operational spec**: markdown that explains the workflows the
  pack supports, for example which sheet replaces which screen. It is
  given to agents as retrieval context. It is documentation, not executable.
- metadata: owner, workspace, visibility, groups, status.

### Pack versions

- A pack has a stable identity and a sequence of versions.
- A version is `Draft` until published. A published version is immutable.
- An agent binds to a pack and either a pinned version or "latest
  published". Pinning is the default for published agents.
- Validation runs on publish: unique API names, resolvable value types and
  link ends, resolvable implementation keys, and mappings that reference
  existing source fields.

### Import and export

A pack version can be exported to and imported from JSON (the "ontology
file"). Mappings may be supplied as a separate JSON document (the "mapping
file"). Import creates a new draft version; it never edits a published
version. The structured tables, not the files, are the source of truth.

## System object types

LumoraOntology also describes Lumora's own resources so that agents and apps
use one model for everything. These types are defined by the platform, have
`System` backing sources, and cannot be edited by tenants:

`Workspace`, `Agent`, `Thread`, `Message`, `File`, `KnowledgeFile`,
`User` (limited properties), `ActionLogEntry`, `Run`.

Learning-domain types (for example `Learner`, `Lesson`, `ExamAttempt`) can
be added as system types when a use case needs them.

## What replaces the current model

| Former model (removed) | Replacement (Existing) |
| --- | --- |
| `AgentOntologyEntity`: per-agent row with an `OntologyJson` blob | Ontology pack, versions, and structured definition tables; agent stores a reference to a pack version |
| `AgentToolEntity` with `AgentToolType` mixing generic and domain kinds | Function definitions plus the function registry; agent scope lists allowed functions |
| `AgentFunctionMappingEntity` (`speakingExaminer` assigned to one agent) | Unchanged in purpose: it records which agent a product feature uses. It is an app-level consumer of an agent, not an ontology function. Rename only if it causes confusion with ontology functions |
