# Sharing with departments

Source: the owner on 2026-11-27. On the Ontology list there was no way to see who an ontology is shared with. The owner
also wants every place that shares something with people to accept departments as well, as agents already do.

Status: **built (2026-11-27)**; tested end to end locally.

## Audit: where Lumora shares

| What | Shared with people | Shared with departments |
| --- | --- | --- |
| Agents | Yes (Use / Manage / Owner) | Yes, since 2026-11-20 (`AgentDepartmentGrants`) |
| Ontologies | Yes (`OntologyPackShares`, ONTO_* permissions) | **No: added here** |
| Agent groups, conversations, plugin connections | No: personal to their owner | — |
| Help center tickets | Assigned to a person or a department (routing, not sharing) | Already |
| Learning content (Language) | No: platform content | — |

The ontology is the only place that shares with people but not with departments.

## Decisions

- **DS-D1: an ontology can be shared with a department, with the same permissions as a person** (view, edit, publish,
  delete, share).
  - Everyone who is currently a direct member of the department gets those permissions.
  - People who join the department gain them, and people who leave lose them.
  - Sub-departments do not count. This is the same rule as agents.
- **DS-D2: someone with both kinds of share gets the union.** Their own share and their department shares add up.
- **DS-D3: the same rules as for people.**
  - Sharing needs ONTO_SHARE.
  - You can only grant permissions you hold.
  - The owner's access cannot change.
- **DS-D4: the Ontology list shows "Shared with".** It shows up to three faces and the departments, then the number of
  people and departments. Clicking it opens the share dialog. It is visible to those who may share the ontology.

## Tasks

- [x] Core: `OntologyPackDepartmentShares` (pack, department, permissions), the access union, the "shared with me"
  list through departments, share API for departments (list, candidates, set, remove), audit, the list summary.
- [x] Language: migration.
- [x] AI SDK: share and summary contracts.
- [x] Web:
  - the share dialog with a Departments section;
  - the "Shared with" column (people and departments);
  - 5 locales.
- [x] Tests, then one end-to-end pass.

## What was built

- Core:
  - `OntologyPackDepartmentShareEntity` (table `OntologyPackDepartmentShares`). It is removed with its pack or its
    department.
  - `OntologyAccessService` returns the union of the person's own share and their department shares.
  - "Shared with me" includes packs reached through departments.
  - New API routes: `GET …/share-candidates/departments`, and `PUT` / `DELETE …/shares/departments/{departmentId}`.
    The shares response gains `departments`.
  - The list response gains `sharing`: the number of people, the first three of them, and the departments.
- Language: migration `OntologyDepartmentShares`. The database was backed up first to
  `dev-tools/db-backups/before-ontology-department-shares-20261127.dump`.
- AI SDK: the department schemas and methods, and `sharing` on packs.
- Web:
  - The share dialog keeps the permission table. One multi-select box picks several people and departments, and each
    is added with View. Departments are rows of the table, showing their member count.
  - The list has a "Shared with" column: department icons and faces, "+N", then "N departments · N people". Clicking it
    opens the dialog.

## Results (2026-11-27)

Test runs: Core 913, Language 870, core web 253, language web 314, AI app kit 101.

`dev-tools/e2e/ontology-department-sharing-live.mjs` passed 14/14:

- A department and a person can be picked at once.
- The department shows as a row with its member count, and it can be given Manage.
- The department's member sees and edits the pack, and finds it in "shared with me".
- The list shows "1 department".
- After the member leaves the department the pack is hidden from them, and the department share can be removed.

## Notes

Agents already share with departments. Their members panel uses the same multi-select, with one role instead of the
permission table.

## One look for adding people (2026-11-27)

The owner liked the ontology share dialog and asked for the same look wherever the app adds people. Changes:

- **Shared component.** `features/people/components/peoplePicker.tsx` holds:
  - `PeoplePicker`, which picks several people and departments at once as chips, with an avatar or department icon and
    an optional warning note;
  - `personOption` / `departmentOption`;
  - `DepartmentIdentity`, a department shown as a table row.
- **Ontology sharing** uses it.
- **Agent members:**
  - The picker, the role and Invite sit on one line.
  - One table lists the owner (crown), then departments, then people, each with a role and a remove button. This
    replaces the separate boxed "Invite" section and the two lists.
- **Department members ("Add people"):** the picker replaces the scrolling checkbox list. People in another department
  show "Currently in …" and are moved when added. The transfer switch stays.
- **Tenant members (platform admin):**
  - The picker searches accounts. This needed the new API `GET /tenants/{id}/member-candidates?search`: active,
    verified accounts that are not members, at most 20.
  - It replaces typing an exact email.
  - Each row shows one status: unverified, account deactivated, or the membership status. The default tenant is shown
    as a star. Before, "Default", "Disabled" and "Active" could all show at once.
- **Kept as they are:**
  - Assigning roles (Users), which picks roles, not people.
  - Help Center ticket and routing owners, where one person or department is chosen from a select.

Results: Core 914, Language 872, core web 253, language web 314; `ontology-department-sharing-live.mjs` 14/14.
Screenshots are `dev-tools/e2e/audit-*.png` (`ui-audit-people-shots.mjs`).

## Agent permissions as checkboxes (2026-11-27)

The owner wanted agent members to get one checkbox per permission, as on an ontology share. The Use / Manage / Owner
role dropdown was not wanted.

- **Core: separate permissions replace the roles.**
  - `AgentPermission` flags: Use 1, Manage 2, Publish 4, Delete 8, Share 16 (the creator holds all).
  - What each one allows:
    - Use: chat.
    - Manage: setup, knowledge, functions, archive and restore.
    - Publish: publish versions.
    - Delete: delete the agent.
    - Share: invite people and departments.
    - Any permission beyond Use also lets the person see the setup and the members.
  - A person's permissions are their own plus their departments' (the union).
  - Nobody gives a permission they do not hold; agent administrators hold them all.
  - Requests take `permissions` (`AGENT_USE`, …). Responses carry `permissions` and, for the caller, `grantable`. `role`
    stays as a derived field for earlier clients.
- **Language: migration `AgentPermissions`.**
  - Existing rows were mapped Use → Use; Manage → Use + Manage + Publish; Owner → all.
  - The database was backed up first to `dev-tools/db-backups/before-agent-permissions-20261127.dump`.
- **Web: the members table has the columns Use · Manage · Publish · Delete · Share.**
  - Use is locked, and a permission the caller lacks cannot be ticked.
  - Inviting adds people and departments with Use.
  - There is a legend under the table.

Results: Core 919, Language 872, core web 253, language web 314, AI SDK 101; `agent-permissions-live.mjs` 10/10.
