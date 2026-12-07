# Phase 15 plan: Remove workspaces

Working tracker. Check a box only after the work is implemented **and** validated; record evidence in the
[evidence log](#evidence-log).

## Resume here

- Updated: 2026-11-18
- Status: **done (2026-11-18)**.
- Blockers: none.

## Why

Workspaces (Phase 3, P3-D1, and Phase 6, P6-D1/D2) were the agent's own delegated decision, never requested by the
user. The tenant already separates data, and Phase 13 added sharing per ontology (ONTO_*) as in the earlier product, so
workspaces only duplicated it and confused the role screen ("Workspace 0/2"). The user asked on 2026-11-18 to remove
them: "mình không cần, vì đã làm cho từng tenant rồi".

## Decisions

| ID | Decision | Status |
| --- | --- | --- |
| P15-D1 | **The tenant is the only boundary.** Tables `Workspaces` and `WorkspaceMembers` and the `WorkspaceId` columns of `Agents`, `Files`, `OntologyPacks` and `OntologySourceFiles` are dropped, with the workspace API, service, web pages and dialogs. | Decided by the user (2026-11-18) |
| P15-D2 | **Access to an ontology** = its owner (the creator, every permission) + shares (ONTO_VIEW, MANAGE, PUBLISH, DELETE, SHARE) + the tenant permission `CAN_MANAGE_ONTOLOGY` (every permission on every ontology). Creating or importing an ontology needs `CAN_CREATE_ONTOLOGY`. They are new rows 89 and 90 (88 is `CAN_MANAGE_NAVIGATION`) (permission codes stay stable, seeded ids are never reused): every role that had `CAN_CREATE_WORKSPACE` (77) or `CAN_MANAGE_WORKSPACE` (78) gets 89 or 90, then 77 and 78 are removed. | Agreed |
| P15-D3 | **Roles inside the Ontology Language** (row security `allRowsRoles`, `restrictedProperties.visibleTo`, automation `notifyRoles`) keep the values Viewer, Editor, Owner, now meaning the caller's role on the ontology: Owner = may publish, Editor = may manage, Viewer = may view. Existing ontology files stay valid. The enum is renamed `OntologyRole`. | Agreed |
| P15-D4 | **Agents**: access comes from agent members, visibility and permissions only. | Agreed |
| P15-D5 | **Data**: before dropping, workspace roles are kept as direct grants: each member (and the workspace's creator, as Owner) gets a share on every ontology of that workspace (Viewer → VIEW, Editor → VIEW+MANAGE, Owner → all) and an agent member row on every agent of that workspace (Viewer → Use, Editor/Owner → Manage), unless they already have one. | Agreed |
| P15-D7 | **Split with the other session** (agreed 2026-11-18): this session does P1–P5, the `lumora-ai-appkit` SDK contracts and Core web outside `ontologyManagement`; the other session does P6 (`ontologyManagement` web) and the ontology E2E scripts once the SDK is repacked. | Agreed |
| P15-D6 | **Files**: new files go to `tenants/{tenantId}/files/{fileId}/original` and `.../derived/{kind}/{name}`. Existing files keep their stored blob names; nothing is moved. | Agreed |

## Tasks

- [x] **P1** Domain and persistence: drop workspace entities, repository, configurations and `WorkspaceId`; rename `WorkspaceRole` → `OntologyRole`; permissions 89/90 added, 77/78 removed.
- [x] **P2** Ontology access by owner, share and `CAN_MANAGE_ONTOLOGY` in every service (packs, sources, objects, actions, automations, connectors, notifier, caller resolver).
- [x] **P3** Agents and files without workspaces (create/update, access, attachments, generated files, file paths).
- [x] **P4** API: remove workspace routes and fields (`workspaceId`, `workspaceName`), pack create policy `CAN_CREATE_ONTOLOGY`.
- [x] **P5** Migration `RemoveWorkspaces` with the P15-D5 data step; DB backup first; peer session told.
- [x] **P6** Web: Ontology page without the workspace selector and dialogs; permission codes; strings in 5 languages.
- [x] **P7** Tests updated; full regression (Core .NET, Language, Core web, web app) and a browser check.

## Evidence log

| Date | Item | Evidence |
| --- | --- | --- |
| 2026-11-18 | P1–P4 | Workspace entities, repository, service, controller and routes removed; `OntologyAccessService` (owner, share, `CAN_MANAGE_ONTOLOGY`; override only for the signed-in caller) in packs, sources, objects, actions, automations, connectors, notifier and caller resolver; `OntologyRole` replaces `WorkspaceRole` (same JSON values); agents and files without `WorkspaceId`; files at `tenants/{tenant}/files/{id}`; pack create/import need `CAN_CREATE_ONTOLOGY`. Core .NET 723/723 (new `OntologyAccessTests`; `AgentWorkspaceTests` and the workspace service tests removed with the feature). |
| 2026-11-18 | P5 | Migration `RemoveWorkspaces` (backup `pre-remove-workspaces-20261118135957.dump`): role grants 77→89, 78→90; workspace members and creators became pack shares (1) and agent members (69); tables and columns dropped. It also carries two `UserProvider` indexes from the external sign-in work that was in the packed Core. SDK (`lumora-ai-appkit`): workspaces API and types removed, `OntologyRole`, tests 95/95; a deprecated `WorkspaceRole` alias kept the installed web building until P6, then was removed. Language 867/868 (the failure is the external sign-in work's `Auth.ExternalProviders` endpoint, not this phase). |
| 2026-11-18 | P6 | Other session: Ontology list without the workspace select and menu, New pack behind `CAN_CREATE_ONTOLOGY`, shared packs in the list, workspace dialogs deleted, roles worded per ontology; `PermissionCode.WorkspaceCreate/Manage` and `ApiTag.Workspaces` removed. Browser: `ontology-layout-live` 32/32, `phase12-live` 18/18, `phase13-live` 13/13 (test packs archived afterwards). |
| 2026-11-18 | P7 | Core .NET 723/723; Language 867/868 (the external sign-in work's `Auth.ExternalProviders` endpoint, not this phase); SDK 95/95; Core web typecheck and lint clean, 209/209; web app 316/316; `shell-navigation` 28/28, `settings-page` 13/13, `settings-agents` 8/8. |
