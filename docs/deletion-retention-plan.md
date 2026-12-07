# Deletion and retention

Source: the owner on 2026-11-26, after feedback that many things cannot be deleted ("restricted") and the app will fill
with data nobody can remove: everything must be deletable, important deletions confirmed as "delete all related data".

Status: **built (2026-11-26)**; tested end to end locally.

## What was there

- 126 foreign keys `RESTRICT` / `NO ACTION`: a user is referenced by 25 tables, a tenant by 17, an agent by 9, an
  ontology pack by 7. Any related row blocks the delete.
- Delete endpoints only for "empty" objects: an inactive user with no data, an agent never chatted with, an unused AI
  model, an unpublished empty study path. Tenants can only be deactivated.
- One retention rule: a tenant's "Files of archived agents" (days, 0 = off), purged by the job "Release files of
  archived agents". Conversations and the agents themselves are kept.

## Decisions

- **DR-D1: deleting moves an object to the trash; the retention period then deletes it for good.** Every deletable
  kind follows the "Files of archived agents" model: deleted (or archived) objects are hidden and can be restored; after
  the kind's retention period a job deletes them permanently with everything related. "Delete permanently now" is
  available in the trash. Retention 0 = kept in the trash until someone deletes it.
- **DR-D2: one place to manage it.** Settings → **Retention**: the retention days per kind (the tenant's kinds), the
  existing "Files of archived agents", and the trash (restore, delete permanently). Platform kinds (users, tenants, AI
  models) have the same section for those with the platform permissions. Default retention 30 days.
- **DR-D3: permanent deletion removes everything related, with a preview.** The confirmation lists what goes (for
  example "12 conversations, 340 messages, 5 knowledge files"); important kinds (tenant, user, agent, ontology pack, AI
  model, study content) ask to type the name. Rows go by database cascade; files in Blob Storage and provider resources
  (knowledge, conversations) are released by the kind's handler before the rows; large deletions run in the background
  (a purge request announced on Service Bus, as the rest of background work).
- **DR-D4: personal data is deleted with its owner; shared objects lose their author.** Deleting a user deletes their
  chats, attempts, XP, progress, memberships, attachments and support messages; agents, groups, knowledge files, help
  articles and settings they created stay with the tenant, with the author cleared. History that only points at a
  catalog item (the AI model a message used, the pack version a run read) is unlinked, not deleted.
- **DR-D5: audit logs are never deleted or changed.** `AuditLogs` and `PaymentAuditLogs` keep the ids of deleted
  users and tenants as plain values: their foreign keys are removed, so deleting never touches them.
- **DR-D6: an account with a subscription still running cannot be deleted** (a paid tier whose period has not ended),
  nor a tenant that bills one. Everything else related to a deletable account goes. (Before a real release, deleting
  accounts will be limited to deactivation; this rule stays as the guard.)
- **DR-D7: products add their kinds** with `AddLumoraDeletable` (Language: study paths, study lessons, integrated study
  levels, reading/listening lessons); Core declares tenants, users, AI models, agents, agent groups, conversations,
  ontology packs and evaluation suites. Small settings objects (domains, roles, departments, templates, promotions,
  help articles, legal documents) are deleted at once after confirmation, their dependants removed with them.
- The mobile app is not part of this phase.

## Kinds

| Kind | Scope | Trash state | Permanently removes |
| --- | --- | --- | --- |
| Tenant | platform | `Tenants.DeletedAt` (new) | members, domains, agents, packs, chats, attempts, XP, tickets, … (everything tenant-scoped) |
| User | platform | `User.DeletedAt` (new) | memberships, chats, attachments, attempts, progress, XP, devices, tickets' messages |
| AI model | platform | `AiModelDeployments.DeletedAt` (new) | agent model choices, its runs and usage records; messages keep their text |
| Agent | tenant | `Agents.ArchivedAt` | chats, files, knowledge, groups' memberships, bindings, runs |
| Agent group | tenant | `AgentGroups.DeletedAt` | conversations, messages, attachments, runs |
| Conversation | tenant | `AgentChatSessions.DeletedAt` | messages, attachments, runs |
| Ontology pack | tenant | `OntologyPacks.ArchivedAt` | versions, objects, edits, actions, proposals, source files; agents keep running without it |
| Evaluation suite | tenant | `AgentEvaluationSuites.ArchivedAt` | cases, runs, results |
| Study path / lesson, integrated level, reading/listening lesson (Language) | tenant | `DeletedAt` (new) | questions, units, attempts and progress on them |

Lumora's own ontology packs (system packs) are not deletable; they are restored from the defaults.

## Tasks

- [x] Core: `DeletedAt`/`DeletedByUserId` on tenants, users, AI models; `RetentionSettings` (tenant or platform, kind,
  days) and `DataPurgeRequests`; foreign keys reclassified (cascade / set null / removed for audit logs); migration.
- [x] Core: `AddLumoraDeletable` (kind, handler: preview, list due, purge, restore), purge requests on background
  work, the daily job "Delete expired items", retention and trash API, audit events, the subscription guard.
- [x] Core handlers: tenant, user, AI model, agent, agent group, conversation, ontology pack, evaluation suite; delete
  endpoints that refused non-empty objects now move them to the trash.
- [x] Language: the content kinds (five: integrated units too), their `DeletedAt`, query filters, handlers; foreign keys; migration.
- [x] Web: Settings → Retention (days per kind, archived agent files, trash with restore / delete permanently), the
  preview dialog with type-to-confirm, delete actions on users, tenants, AI models and the content pages.
- [x] Tests, then one end-to-end pass.

## What was built

- Core: `Lumora.Core.Application/Features/DataLifecycle` (kinds, `IDeletableHandler`, `AddLumoraDeletable`, the daily job
  "Delete expired items" `data.delete-expired` at 03:00), `Lumora.Core.Infrastructure/Features/DataLifecycle` (the
  service, the eight Core handlers, `RetentionSettings`, `DataPurgeRequests`), `DataLifecycleController`
  (`/api/data-lifecycle/...`, CAN_VIEW_SETTINGS plus each kind's permission), permanent deletions on the
  `data-purge` queue. Trashed accounts, tenants and AI models are hidden by query filters; a trashed account is
  inactive and signed out.
- Foreign keys: 176 cascade, 27 set null; the 5 left restricted are cleared by the handlers first. `AuditLogs` and
  `PaymentAuditLogs` have no foreign keys. Language migration `DeletionAndRetention` (backup
  `dev-tools/db-backups/before-deletion-retention-20261126.dump`).
- Language: study paths, study lessons, integrated levels and units, reading/listening lessons (platform kinds,
  CAN_DELETE_LEARNING); their "Delete" endpoints move to the trash; the content pages no longer require unpublished or
  empty content (except the last published lesson of a published path).
- Web: Settings → Retention (periods per kind, "Files of archived agents" moved here, the trash, permanent deletions),
  `MoveToTrashDialog` on users, tenants and AI models, `DeletePermanentlyDialog` with what goes and type-to-confirm.
- Audit: trash, restore, purge request, purge and retention changes are audited with the actor's tenant; a platform
  kind deleted by its retention (no person, no tenant) is recorded only in `DataPurgeRequests` (audit entries always
  carry a real tenant).

## Results (2026-11-26)

Core 894 tests, Language 867, core web 252, language web 314; `dev-tools/e2e/deletion-retention-live.mjs` 38/38:
Retention lists Core and Language kinds; an agent trashed, restored in the UI, trashed and deleted permanently from
the trash dialog (name typed); an account blocked by a running subscription, then trashed from the Users page, unable
to sign in, deleted for good with its memberships while its audit entries stayed; the current tenant refused; a tenant,
an AI model and a published study path with a lesson trashed and deleted; an agent past its retention deleted by
"Delete expired items" (reason Retention).

Note: the retention applies to everything already in the trash. The first local run of the job deleted 106 archived
agents older than the retention (all E2E leftovers, names "E2E …"); they are in the backup above.

## Fix (2026-11-27): retention is for Owner and Admin

The owner saw that a Member could open Settings → Retention and change the tenant's retention periods. The cause:
tenant kinds were listed to everyone, and changing them needed `CAN_UPDATE_SETTINGS`, which every member holds for
their own settings.

The fix uses a new tenant permission, `CAN_MANAGE_RETENTION` (95), which Owner and Admin have by default:

- It is needed to see and change the tenant's retention periods, the "Files of archived agents" setting
  (`PUT /settings/agent-retention`) and the tenant's permanent deletions.
- The trash still follows each kind's own permission.
- The kinds "Deleted conversations" and "Deleted agent groups" also need it. Before the fix, a member could purge any
  conversation by its ID.
- A member sees no Retention area at all.

Supporting changes:

- Language migration `RetentionPermission`, backed up first to
  `dev-tools/db-backups/before-retention-permission-20261127.dump`.
- `tenant-roles-live.mjs` now passes 35/35, and `deletion-retention-live.mjs` still passes 41/41.

## Pending verification

| Item | Needs |
| --- | --- |
| Large tenant purge | A tenant with real volume: time and locks of the per-table sweep |
| Provider resources | Knowledge and conversations removed on the real Foundry project (local runs used none) |
