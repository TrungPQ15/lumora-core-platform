# Email campaigns

Source: the owner on 2026-11-28. The Email menu has templates, settings and the delivery log, but no way to write an
email to people. The owner wants two kinds of email:

- **promotions**;
- **announcements**.

Either kind goes to one of these audiences:

- everyone in the workspace;
- one or more departments;
- one or more chosen people.

Status: **built (2026-11-28)**; tested end to end locally with the SMTP sink.

## What exists today

- `EmailDispatcher` is the one way Lumora sends email. It applies the workspace's sender, the suppression list, the
  emails-per-minute limit and test mode. It writes every attempt to the delivery log (`EmailDeliveries`).
- Every email is placed in the platform layout with the workspace's branding: logo, accent colour, footer and legal
  links.
- Background work is announced with a queue message: `AddLumoraBackgroundWork` with a trigger on saved rows. A trigger
  can delay the announcement with `NotBefore`. The "Resume background work" job catches anything a lost message left
  behind.
- `PeoplePicker` picks people and departments together.
- The trash and retention apply to every deletable kind (`AddLumoraDeletable`).

Campaigns build on all of these; none of them is rewritten.

## Decisions

- **EC-D1: two kinds.**
  - A **promotion** is marketing. People can opt out of promotions per workspace: in Settings › Notifications, and
    through an unsubscribe link in every promotion. The link also goes in the `List-Unsubscribe` header, with one-click
    support for mail apps.
  - An **announcement** is a service message. It goes to everyone chosen; nobody can opt out of it.
  - An announcement can also be posted to the notification bell ("Also show in notifications").
- **EC-D2: the audience** is everyone in the workspace, or any mix of departments and people, picked with the shared
  `PeoplePicker`.
  - Departments count their direct members, the same rule as sharing.
  - People who are in several picked groups get one email.
  - Only active, verified people with an active membership are counted.
  - The editor shows how many people the email will reach.
- **EC-D3: the recipient list is fixed when sending starts.**
  - Each recipient is a row with a status: Waiting, Sent, Failed or Skipped, and the reason.
  - The campaign keeps the counts.
  - The report lists each person with `PersonIdentity`.
- **EC-D4: content comes from a template** (owner, 2026-11-28: "soạn các mẫu email, sau đó chọn mẫu từ template").
  - Email templates gains **Your templates**. These are templates the workspace writes itself, with the same editor as
    Lumora's own emails: languages, drafts, publishing, versions, preview and test.
  - A template is stored as an email with the event key `custom.{id}` (`EmailCustomTemplates`). Its variables are
    `{{first_name}}`, `{{recipient_name}}` and `{{workspace_name}}`. It starts from a short greeting in each language.
  - A campaign only **chooses a published template**. When the emails go out, they use the template's published
    content in the workspace's language, else English, else any published language.
  - The email is placed in the workspace's layout and branding, like every Lumora email.
  - The campaign page shows a live preview and can send a test to yourself.
  - A template that a scheduled campaign, or one being sent, uses cannot be deleted. Deleted templates go to the trash
    (kind `email-templates`).
  - A first version that let you write a Markdown body in the campaign itself was replaced the same day.
- **EC-D5: the lifecycle** is Draft → Scheduled (optional) → Sending → Sent.
  - A scheduled or sending campaign can be **cancelled**. Cancelling stops the people still waiting; it does not undo
    what was already sent.
  - Only drafts and scheduled campaigns can be edited; editing a scheduled one returns it to draft.
  - Any campaign can be **duplicated** into a new draft.
  - Deleting moves the campaign to the trash (kind `emailCampaigns`). A campaign that is sending cannot be deleted
    until it is cancelled.
- **EC-D6: sending.**
  - The queue `email-campaigns` is announced when a campaign starts sending, or at its scheduled time
    (`NotBefore`). No polling.
  - A worker claims one campaign with a lease and sends a batch through `EmailDispatcher`. That keeps the suppression
    list, test mode, the per-minute limit and the delivery log (event key `campaign`).
  - When the limit is reached, the campaign waits a minute and the queue is announced again.
- **EC-D7: permissions** (tenant scope; Owner and Admin by default):
  - `CAN_VIEW_EMAIL_CAMPAIGNS` (96): see campaigns and their reports.
  - `CAN_SEND_EMAIL_CAMPAIGNS` (97): create, edit, test, send, schedule, cancel, duplicate and delete.
  - Every change is written to the audit log.
- **EC-D8: where it lives.**
  - Email › **Campaigns** (`/admin/email-campaigns`), first in the Email menu group.
  - A campaign opens as a page with two tabs: Content (editor and preview) and Recipients (report).
  - The opt-out switch is in Settings › Notifications.
  - The unsubscribe page is public (`/email/unsubscribe`).

## What was built

- **Core:**
  - Entities: `EmailCampaigns` (with `TemplateKey`), `EmailCampaignRecipients`, `EmailCampaignOptOuts` and
    `EmailCustomTemplates`.
  - `EmailCampaignService`:
    - CRUD, the audience count, preview, test, send or schedule, cancel, and the recipient report;
    - the people and department pickers, and the template options;
    - the worker (queue `email-campaigns`, a lease, batches of 25, and a one-minute pause at the per-minute limit);
    - the promotions opt-out, and unsubscribe tokens through ASP.NET Data Protection.
  - `List-Unsubscribe` and one-click `List-Unsubscribe-Post` headers (`EmailEnvelope`, SMTP).
  - Bell notices for announcements, with the placeholders filled in.
  - Permissions 96 and 97. Trash kinds `email-campaigns` and `email-templates`. Audit actions `EmailCampaign*`.
  - The template service now covers the workspace's own templates: list, get, draft, publish, versions, preview and
    test. It adds `POST /email-templates/custom` and `PUT /email-templates/{key}/name`.
  - Public API: `GET`/`POST /email-unsubscribe`, and `POST /email-unsubscribe/one-click`.
- **Language:**
  - Migrations `EmailCampaigns` and `EmailCampaignTemplates`.
  - Backups first: `dev-tools/db-backups/before-email-campaigns-20261128.dump` and
    `before-email-campaign-templates-20261128.dump`.
  - The test of endpoint permissions allows the three public unsubscribe endpoints.
- **Web:**
  - Email › **Campaigns** (`/admin/email-campaigns`). The list has filter tabs, search, a ⋯ menu (open, duplicate, cancel,
    delete) and results bars.
  - The campaign page has these parts:
    - Basics: the name, and promotion or announcement.
    - Email template: choose a template, see where it is published, and a link to edit it.
    - Audience: everyone, or departments and people picked together, with a live count.
    - A live preview on the right.
    - Send me a test, Save draft, and Send… (now or at a time).
    - After sending starts, a results page with counts and each recipient (`PersonIdentity`).
  - Email templates gains a **Your templates** tab, a New template dialog, and a ⋯ menu (edit, rename, delete).
  - Settings › Notifications has a **Promotional emails** switch.
  - The public page `/email/unsubscribe` changes nothing until the person confirms, and can subscribe them again.
  - Five locales.

## Results (2026-11-28)

Test runs: Core 933, Language 873, core web 255, language web 314.

`dev-tools/e2e/email-campaigns-live.mjs` passed 20/20:

- **The template.** Create it in Your templates, write it and publish it.
- **The campaign editor.**
  - The campaign chooses the template.
  - A department and a person reach 2 people.
  - The preview shows your name and the unsubscribe line.
  - The test arrives.
- **Sending.**
  - Send now: both are sent, each with their own name.
  - Each email carries the unsubscribe link and the one-click headers.
  - The report lists both, and the delivery log has both emails.
- **Unsubscribing.**
  - Opening the public link changes nothing.
  - Confirming unsubscribes the person.
  - A second promotion skips them (`opted_out`).
- **Schedule and cancel.**
  - A campaign can be scheduled.
  - Its template then cannot be deleted (409).
  - Cancelling stops it.
- **The list and the trash.** The list shows the template, and a deleted campaign goes to the trash.
- **Settings.** Settings › Notifications shows promotions off for the person.

Screenshots in `dev-tools/e2e/`:

- `email-templates-custom.png`
- `email-campaign-editor.png`
- `email-campaign-results.png`
- `email-unsubscribe.png`
- `email-campaigns-list.png`
- `email-promotions-setting.png`

## Production notes

- Create the Service Bus queue `email-campaigns` (local development uses the in-process transport).
- Set `Email:PublicWebBaseUrl` and `Email:PublicApiBaseUrl`. Without them promotions have no unsubscribe link (the
  line stays as text) and no one-click header.

## Not in this version

- Open and click tracking (privacy first; can come later with consent).
- Audiences outside the workspace (imported contact lists), and A/B tests.
- One campaign with text in several languages: the author writes in the language of the audience.
