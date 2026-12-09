# External sign-in (Google, Facebook, Microsoft)

People sign in to any Lumora product with Google, Facebook or a Microsoft account, next to
email and password. Core owns the flow; products only configure provider credentials.

## Flow

The API runs the OAuth authorization-code flow with the ASP.NET Core handlers
(`Microsoft.AspNetCore.Authentication.Google`, `.Facebook`, `.MicrosoftAccount`). The provider's own tokens are never stored.

1. The client creates a random `codeVerifier` and keeps it (web: `sessionStorage`, mobile: memory).
2. It opens `GET api/auth/external/{provider}/start?mode=signin|link&returnUrl=…&codeChallenge=…`
   (`codeChallenge` = base64url SHA-256 of the verifier). `returnUrl` must be on an origin in
   `Cors:AllowedOrigins` or listed in `ExternalAuth:AllowedReturnUrls` (mobile deep links).
3. The handler redirects to the provider, which returns to `api/auth/external/callback/{provider}`.
   The handler then hands over to `GET api/auth/external/{provider}/complete`.
4. `complete` turns the provider identity into a **ticket**: a data-protected payload valid for
   3 minutes (provider, provider user id, email, whether the provider verified it, names, mode,
   the linking user, the code challenge). It redirects to `returnUrl#ticket=…`, or to
   `returnUrl#externalError=<code>` when the provider failed or the person cancelled.
5. The client posts the ticket with its verifier:
   - `POST api/auth/external/exchange` (`mode=signin`) answers exactly like `auth/signin`: a
     profile (cookies on web, `MobileSessionResponse` on mobile), a two-factor challenge, or
     `{ requiresEmailVerification, email }`.
   - `POST api/auth/external/link` (`mode=link`, signed in) links the identity to the current user.

The verifier binds the ticket to the client that started the flow, so a ticket sent to someone
else cannot sign them in to the sender's account or link the sender's identity to theirs. A ticket
is accepted once per API instance (memory replay guard) and expires after 3 minutes.

## Account rules

| Case | Result |
| --- | --- |
| Identity already linked | Sign in as that user (2FA still applies) |
| Email matches a user, provider verified the email (Google) | Link, then sign in. An unverified local account is verified and its password removed (pre-registration takeover) |
| Email matches a user, provider does not verify emails (Facebook, Microsoft) | Refused: sign in the usual way, then link the provider in Settings |
| No user, provider verified the email | Create a verified, active user in the public tenant of the host, link, sign in |
| No user, email not verified by the provider | Create the user, link, send the email code; the client continues on the verify-email screen |
| No email from the provider | Refused |
| Tenant of the host is not public and the person has no account | `RegistrationDisabled` |

New users accept the Terms and Privacy Policy through the existing legal acceptance gate.
Unlinking is refused when it would leave the user with no way to sign in (no password and no other
provider).

## Configuration (`ExternalAuth`)

A provider is enabled only when its credentials are set; `GET api/auth/external/providers` lists the
enabled ones so clients hide the other buttons. Secrets belong in user secrets or Key Vault, never
in committed `appsettings` files.

```json
"ExternalAuth": {
  "AllowedReturnUrls": ["lumoraads://auth/external"],
  "Google": { "ClientId": "", "ClientSecret": "" },
  "Facebook": { "AppId": "", "AppSecret": "" },
  "Microsoft": { "ClientId": "", "ClientSecret": "", "TenantId": "common" }
}
```

The product's `appsettings.json` carries this skeleton with empty values. Locally the values come
from user secrets (`dotnet user-secrets set "ExternalAuth:Google:ClientId" …` in the API project);
on Azure they come from Key Vault (loaded when `KeyVault:Uri` is set), where `--` stands for `:`:

| Key Vault secret | Value |
| --- | --- |
| `ExternalAuth--Google--ClientId` / `ExternalAuth--Google--ClientSecret` | Google OAuth client (Web application) |
| `ExternalAuth--Facebook--AppId` / `ExternalAuth--Facebook--AppSecret` | Facebook app with Facebook Login |
| `ExternalAuth--Microsoft--ClientId` / `ExternalAuth--Microsoft--ClientSecret` | Entra app registration (Web platform) |
| `ExternalAuth--Microsoft--TenantId` | Only to restrict accounts (`consumers`, `organizations` or a directory id); default `common` |

Each environment also needs its web origin in `Cors:AllowedOrigins`, since return URLs are limited
to those origins.

Step-by-step provider setup (where to find each ID and secret): [`lumora-ads/docs/external-sign-in-setup.md`](../../lumora-ads/docs/external-sign-in-setup.md).

Redirect URI to register at each provider: `{api origin}/api/auth/external/callback/{provider}`. When a web app
serves the API under its own host (a `/api` rewrite, as `lumora-ads-web` does in production since 2026-12-08), the
provider's correlation cookie is set on the web host, so the API builds the callback from the `X-Forwarded-Host` the
web app sends when that host is a `Cors:AllowedOrigins` entry. Register the web host's address too:
`{web origin}/api/auth/external/callback/{provider}`.
(`google`, `facebook`, `microsoft`).

## Database change

`UserProvider` gains unique indexes on (`Provider`, `ProviderUserId`) and (`UserId`, `Provider`).
Every product must add a migration after updating the Core packages.

## Checklist

- [x] Backend: options, handlers, ticket protector, `ExternalLoginService`, repository queries, endpoints
- [x] Backend: tests (`ExternalSignInTests`: ticket, PKCE, return URL, claims, account rules, unlink
  guard; `ExternalSignInHttpTests`: the full Google round trip through the real handler with
  Google's endpoints answered in-process, cancellation, provider listing)
- [x] Web: provider buttons on sign-in and register start the flow; ticket exchange, 2FA, trust device, verify email
- [x] Web: Settings → Security → linked accounts (link, unlink)
- [x] Mobile: provider buttons via the system browser and the `lumoraads://auth/external` deep link
  (typecheck, lint, Jest; not yet run on a device)
- [x] Product migration in `lumora-ads`: the indexes went into `20261118070453_RemoveWorkspaces`
  (generated from a Core pack that already held them) and are applied to the local database
- [x] Pack Core and the web kit; `lumora-ads` tests (868 pass) and `lumora-ads-web`
  typecheck and tests (316 pass); local API on :5091 restarted
- [ ] Live check against real provider apps (needs the owner's client IDs and secrets)

## Deferred

- Sign in with Apple: removed on 2026-11-18 because there is no Apple developer account yet. Adding
  it back means the `AspNet.Security.OAuth.Apple` handler, an `Apple` options block (Services ID,
  Team ID, key ID, `.p8` private key), the provider id in Core, web and mobile, and an HTTPS,
  non-localhost callback. The iOS app must offer it before release if it offers any other
  third-party sign-in (App Store Review Guideline 4.8).

- Behind a reverse proxy the API must honour `X-Forwarded-Proto`/`Host` (forwarded headers), or the
  handlers build `http://` redirect URIs that the providers reject.
- Accepting an invitation with a provider: the invitation page keeps its token in the URL fragment,
  which the provider round trip replaces, so the provider buttons are hidden there for now.
- An account created through a provider has no password. Setting one needs the password reset
  flow, which is not available yet.

- Mobile uses the system browser (`Linking`); an in-app auth session
  (`ASWebAuthenticationSession`, Custom Tabs) needs a native module.
- Microsoft work and school accounts are treated as unverified emails; trusting them would need the
  OpenID Connect `xms_edov` claim.
