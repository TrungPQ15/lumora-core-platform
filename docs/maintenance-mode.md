# Maintenance mode

Status: **built (2026-11-26)**.

The API enforces maintenance itself. Before, it only reported a flag at `/api/system/status`, and the web asked for it every
minute. Every other request still worked, so a client like Postman, or a script that changed the status answer, could
keep using the API.

## Turning it on and off

In Azure: the API's App Service, **Settings → Environment variables**. Changing a setting restarts the app.

| Setting | Value |
| --- | --- |
| `Maintenance__Enabled` | `true` to start, `false` (or remove it) to end |
| `Maintenance__Message` | Optional text returned with every refused request; default "Lumora is currently under maintenance." |
| `Maintenance__StartedAt` | Optional, ISO 8601 (for example `2026-12-01T20:00:00+07:00`); shown on the maintenance page |
| `Maintenance__EstimatedEndAt` | Optional, ISO 8601; shown on the maintenance page and sent as `Retry-After` |

Locally the same keys go in `appsettings.Development.json` (the `Maintenance` section, read again without a restart)
or as environment variables before `start-api.sh`.

## What happens

- **Every request** gets `503 Service Unavailable`, for every person and role alike, with
  `{"code":"MAINTENANCE","message":"…"}`, `Cache-Control: no-store` and, when an end time is set, `Retry-After`
  (`MaintenanceMiddleware`).
- **Still open** (endpoints marked `[AllowDuringMaintenance]`): `/api/system/status` (the maintenance page reads it), the
  SePay and Stripe payment webhooks (a payment made just before maintenance is still recorded), and `/health/live` and
  `/health/ready` (Azure must not replace instances because of planned maintenance). A product marks its own endpoints
  the same way, or with `.WithMetadata(new AllowDuringMaintenanceAttribute())` for minimal endpoints.
- **Background work and jobs keep running**: they are messages and timers, not requests.
- **Web**: the API transport (`baseApi`) opens `/maintenance?returnTo=<page>` on that answer, for any request, streams
  included. Nothing polls. The maintenance page checks the status when it opens, when the tab comes back into view and on
  Retry, then returns the person to the page they were on (only paths inside the app).
- The mobile app does not handle the answer yet (a later phase).

## Verified (2026-11-26)

Core 894 tests, Language 870, core web 251, language web 316; `dev-tools/e2e/maintenance-live.mjs` 13/13 in a browser:
no status calls in 70 seconds of normal use (before: one a minute) nor on the maintenance page, 503 `MAINTENANCE`
with `Retry-After` and the CORS header, status, health and the SePay webhook open, the web redirected to
`/maintenance?returnTo=/agents`, and Retry returned to `/agents` once maintenance was off.
