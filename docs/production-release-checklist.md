# Production release checklist

Security review before the first production release (2026-12-07). The first part lists what changed in code. The second
part lists what the owner must set or do at deploy time, because code cannot do it.

## Changed in code

| Area | Change | Where |
| --- | --- | --- |
| Simulated payments | `POST subscriptions/upgrade` and `POST subscriptions/payments/{id}/simulate` answer 404 outside Development. They could mark a plan as paid without money changing hands. Real payments use Stripe checkout or bank transfer. | `SubscriptionsController` |
| API description | `swagger.json` is served only in Development (before: every environment). | `UseLumoraCore` |
| Client address behind Azure | Outside Development, the API reads `X-Forwarded-For` / `X-Forwarded-Proto` from the App Service front end (last hop only), so per-IP rate limits apply per user, and HTTPS redirection works. HSTS is on. | `UseLumoraCore` |
| Web app proxy | Requests from the addresses in `ForwardedHeaders:TrustedProxies` take the client from the next `X-Forwarded-For` value. | `TrustedProxyClientAddressMiddleware` |
| Security headers | Every API answer: `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy`. Ads and Language web: the same plus HSTS, and no `X-Powered-By`. | `UseLumoraCore`, `next.config.ts` |
| Sign-in | 5 wrong passwords for one email within 15 minutes lock that email's password sign-in for 15 minutes (`AUTH_TOO_MANY_ATTEMPTS`, 429). Unknown emails take as long as wrong passwords. The lock is in memory, per API instance. | `SignInThrottle`, `UserService` |
| Rate limits | Sign-in, sign-up, `verification-code` and `verify-email` share the `authentication` policy: 30 per minute per client IP. Before, sign-up and the email-code endpoints had no limit, and sign-in was 10 per minute (too low for an office behind one IP). | `RateLimitPolicies.Authentication` |
| Department audit | Create, edit, delete, add members, move a member and remove a member are written to the audit log, with the department name. The audit list now returns `entityName` (only the metadata's `name`, at most 120 characters; the rest of the metadata stays withheld) and the page shows it in place of an id fragment. | `DepartmentService`, `AuditLogReader` |
| Photo metadata | Avatars, logos, chat and group images are stored without GPS, camera and other hidden details; colour profile and JPEG rotation stay. | `ImageMetadata`, see [file-upload-security.md](file-upload-security.md) |
| Messaging channels | Agents answer customers on Telegram and Messenger, with handoff to the customer inbox. New tables, 2 permissions, the `channel-replies` queue and anonymous, signed webhooks. | [agent-channels.md](agent-channels.md) |
| Channel connect links | An admin sends a link; the customer signs in with Facebook and picks their Page, which is attached to the agent. One Page per agent (link and paste). New table `ChannelConnectLinks`, anonymous `api/channels/messenger/connect/*` endpoints behind the `channelConnect` limit (30 per minute per IP), and the Graph API moves from v21.0 to v26.0. | [agent-channels.md](agent-channels.md#connect-links) |
| Product wording | Ads web overrides the remaining Core strings written for the learning product (plans subtitle, help categories, dashboard, role descriptions and others); the guard test now also catches "learning", a bare "học", "tutor" and "schools". The welcome notification no longer says "learning workspace". | `lumora-ads-web/src/ads/i18n`, `NotificationService` |
| GitHub token | The package token written into `nuget.config` (Ads, Language) and `.yarnrc.yml` (Ads web, Language web, Ads extension) is replaced by `GH_PACKAGES_TOKEN` from the environment, like the other repositories. | those files |
| Error codes and settings | Every server error has its own code; the web words it in the reader's language. Sign-in errors changed code (status unchanged). New optional settings, defaults as before: `Auth:DeviceTrust:IdleDays`, `Billing:Reminders:*`, `Jobs:HistoryKeepDays`, `Jobs:MaxParallelRuns`, `Messaging:ConcurrentCallsPerQueue`, `Billing:BankTransfer:QrImageBaseUrl`/`QrTemplate`. `JobRuns` gains `OutputKind` and `OutputCount` (Ads migration `JobRunOutputKind`). | [hardcode-audit.md](hardcode-audit.md) |

Already in place and checked: Stripe webhooks verify the signature; the SePay webhook compares its key in constant time
and limits the body; JWT validates issuer, audience, lifetime and key; auth cookies are HttpOnly, Secure outside
Development and SameSite=Lax; chat code blocks are escaped (Shiki) and diagrams run in Mermaid strict mode; email
previews render in `srcdoc` frames; `appsettings.Development.json` and `local.settings.json` are git-ignored; role and
department changes cannot grant more than the caller holds (`IAuthorityGuard`); uploads follow
[file-upload-security.md](file-upload-security.md).

## Owner actions before go-live

1. **Revoke the GitHub token** that was written into the files above (GitHub → Settings → Developer settings →
   Personal access tokens). It may already be in git history. Create a new one with `read:packages` only, and put it
   in `GH_PACKAGES_TOKEN` on your machine (for example in `~/.zshenv`) and in the CI secrets.
2. **Rotate local development keys** that live in the ignored `appsettings.Development.json` and `local.settings.json`
   files if those files were ever shared or copied outside this machine (Foundry key, the Entra client secret, the
   Service Bus connection string, the email password). Production must use its own values in Key Vault.
3. **Sign-in cookies without a custom domain.** Two `*.azurewebsites.net` hosts are different sites for the browser,
   so the API's SameSite=Lax cookies are not sent. Build the web app with
   `LUMORA_API_PROXY_TARGET=https://<api-app>.azurewebsites.net` and `NEXT_PUBLIC_API_URL=/api` (both build-time).
   The web app then serves the API under its own host, including chat streaming and voice WebSockets.
   - Keep the web origin in the API's CORS list (WebSocket origin checks use it).
   - Set `ForwardedHeaders__TrustedProxies` on the API to the web app's outbound IP addresses (Azure portal → web app
     → Networking → Outbound addresses, comma-separated). Without it, all users share one rate-limit bucket.
   - The Ads extension's `VITE_LUMORA_ADS_API_URL` then points at `https://<web-app>/api`, and its web URL at the web
     app.
4. **Key Vault secrets** in addition to those already created: `OntologyDatabases--app--ConnectionString` (optional:
   a read-only login; without it Core's packs read the product database through `ConnectionStrings:Postgres`, always in
   a READ ONLY transaction), `LumoraAds--ScriptTicketKey` (at least 32 characters; the same value as the Apps Script property
   `TICKET_KEY`), the Stripe secret and `whsec_` webhook secret if cards are on, and the SePay webhook key if bank
   transfer is on.
5. **Environment**: `ASPNETCORE_ENVIRONMENT=Production` on the API and Functions (Development turns on simulated
   payments, Swagger and insecure cookies).
6. **Data Protection keys**: the API keeps them in the App Service file system (`/home/ASP.NET/DataProtection-Keys`),
   which survives restarts and is shared by instances of one app. Deleting or re-creating the app, or using deployment
   slots, loses them: connected plugin sign-ins must then be done again.
7. **Schema**: regenerate the idempotent schema script (`dev-tools/prod/lumora-prod-schema.sql`) after the last
   migration of the product you deploy, and run it before the new code starts. Lumora Ads has a migration that
   is not applied locally yet (`20261206163707_CardPaymentsSetting`).
8. **Messaging channels** (see [agent-channels.md](agent-channels.md)):
   - Create the Service Bus queue `channel-replies`.
   - Set `Channels--PublicApiBaseUrl`, and for Messenger `Channels--MessengerAppSecret` and
     `Channels--MessengerVerifyToken`.
   - Apply the `AgentChannels` migration.
   - Messenger for real customers needs Meta App Review (`pages_messaging`).
   - **Connect links**: apply the `ChannelConnectLinks` migration on its own (check `__EFMigrationsHistory` first; stop
     if other migrations are pending). Set `Channels--MessengerAppId`, `Channels--MessengerLoginConfigId` and, when the
     web address differs from `Email--PublicWebBaseUrl`, `Channels--PublicWebBaseUrl`; restart the API. In the Meta
     app, add `https://<web>/connect/messenger/callback` as a valid OAuth redirect URI and create a "Facebook Login for
     Business" configuration (User access token; Pages; `pages_show_list`, `pages_manage_metadata`,
     `pages_messaging`). After deploying, check that the existing Messenger webhook still answers.
9. **Dependency audit** (needs `GH_PACKAGES_TOKEN`, so it could not run here):
   `dotnet list package --vulnerable --include-transitive` in each .NET repository and `yarn npm audit --all` in each web
   repository.

## Not covered by this review

- A penetration test or load test against the deployed environment.
- Content Security Policy for the web apps (needs a nonce setup for Next.js inline scripts; the headers above are in
  place).
- The account lock across several API instances (it is per instance; a shared store would be needed when scaling out).
- Mobile (`lumora-ads-mobile`) and the landing site beyond its existing headers.
