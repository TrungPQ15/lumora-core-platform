# Support requests: notifications, assignment and routing

Working tracker. Check a box only after the work is implemented **and** validated.

## Why

A member's support request reached nobody: no notification, no email, no owner. Support people had to open the
queue to find new requests, and a requester's follow-up went unnoticed. The user asked (2026-11-19) that the people
who may handle support are told, and that a request can be given to a person or a department.

## Decisions (user, 2026-11-19)

| ID | Decision |
| --- | --- |
| SR-D1 | **Channels:** in-app notification (bell) **and** email for the people who handle a request. |
| SR-D2 | **Assignment:** a request has at most one owner: one person or one department. A department means its active members who have `CAN_MANAGE_HELP_CENTER`. People with `CAN_MANAGE_HELP_CENTER` assign, reassign or clear it. |
| SR-D3 | **Who is told:** a new request and a requester's follow-up go to the owner (the person, or the department's members who have `CAN_MANAGE_HELP_CENTER`; none of them → everyone who handles support); without an owner, to every active member with `CAN_MANAGE_HELP_CENTER`. Assigning tells the new owner. Nobody is told about their own action. |
| SR-D4 | **Routing rules:** per topic (category), a default owner (person or department); a new request takes it. Edited in Settings > Platform > Help (`CAN_MANAGE_HELP_CENTER`). |
| SR-D5 | **Queue:** filters Assigned to me (me, or my department) / Unassigned / All, the owner on every row, and the number of open requests waiting for me (mine and unassigned) on the menu entry. |
| SR-D6 | **Email:** three templates (`support.request_created`, `support.request_replied`, `support.request_assigned`), five languages, editable in Email templates; sent after the change is saved and never fail the request (the delivery log records them). |

## Tasks

- [x] **P1** Domain and persistence: `SupportTickets.AssigneeUserId/AssigneeDepartmentId/AssignedAt/AssignedByUserId`, table `SupportRoutingRules`; migration `SupportRouting` in lumora-language (backup taken first).
- [x] **P2** Recipients (handlers by permission, department members), notifier (bell + email), routing on create, notify on requester reply, assign API with audit, queue filter and counts, attention count, routing rules API.
- [x] **P3** Web: owner picker in the request details, queue filters and owner column, menu badge (also on a folded menu group), Settings > Platform > Help & support routing rules, notification texts, template names, 5 languages.
- [x] **P4** Tests (Core `HelpCenterTests`: routing, assignment, filters, recipients), E2E `dev-tools/e2e/ui-review/support-routing.mjs` (21 checks), docs.

## How it works

| Piece | Where |
| --- | --- |
| Owner columns, routing rules | `SupportTicketEntity`, `SupportRoutingRuleEntity`, `ISupportDirectory` / `SupportDirectory` |
| Who is told | `SupportNotifier.RecipientsAsync`: the owner if they still handle support, else the department's members who handle support, else every active member with `CAN_MANAGE_HELP_CENTER`; the actor is skipped; at most 50 |
| In-app notification | type `Support`, link `/admin/help/requests/{id}`, data `kind` = `supportRequested`, `supportRequesterReplied` or `supportAssigned`, plus `subject` and `person`; respects the in-app preference |
| Email | `ISupportEmailOutbox` → `SupportEmailWorker` (API hosted service) → `IEmailDispatcher`; the request never waits for the mail server |
| API | `GET admin/help/tickets?owner=mine|unassigned` (+ `attention`), `GET admin/help/tickets/attention`, `GET admin/help/assignees`, `PUT admin/help/tickets/{id}/assignee`, `GET`/`PUT admin/help/routing`; all `HelpCenter.Manage` |
| Audit | `SupportTicketAssigned`, `SupportRoutingUpdated` |

## Known limits

- Support emails wait in memory in the API process: emails still queued when the process stops are lost (the bell
  notification stays). Moving them to a Service Bus queue needs a new queue resource and a Functions trigger.
- Department members without `CAN_MANAGE_HELP_CENTER` are not told (they cannot open the request); give the
  department's role that permission so its members receive and handle requests.
