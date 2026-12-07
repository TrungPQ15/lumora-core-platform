# Mobile authentication contract

The web app keeps the HttpOnly-cookie contract. Native clients such as
`lumora-language-mobile` can opt in to a token contract instead, implemented in
`AuthController` without changes to the domain, persistence, or migrations.

## Opting in

A request uses the mobile contract only when both conditions hold:

- it sends `X-Client-Platform: mobile`;
- it sends no `Origin` header.

Browsers always attach `Origin` to these POST requests. A request that has one
therefore stays on the cookie contract, even with the mobile header, so a script
running in a web page cannot switch a session to tokens it can read.

## Behavior in mobile mode

| Endpoint | Mobile behavior |
| --- | --- |
| `POST auth/signin`, `auth/2fa/verify`, `auth/verify-email`, `auth/refresh`, `auth/tenant-context` | Returns `MobileSessionResponse` in the body; no auth cookies are set |
| `POST auth/devices/current/trust` | Returns `200` with a `MobileSessionResponse` instead of `204` and cookies |
| `POST auth/refresh`, `auth/logout`, `auth/tenant-context`, `auth/devices/current/trust` | Read the refresh token from the `X-Refresh-Token` header, never from a cookie |
| `POST auth/signin` with 2FA enabled | Unchanged: returns the two-factor challenge |
| `POST auth/external/exchange` | Same as `auth/signin`; the ticket comes from the `lumoralanguage://auth/external` deep link (see `external-sign-in-plan.md`) |
| Every other endpoint | Unchanged; send `Authorization: Bearer <accessToken>` |

`MobileSessionResponse` contains `profile` (the existing `ProfileResponse`),
`accessToken`, `accessTokenExpiresAt`, `refreshToken` and
`refreshTokenExpiresAt`. Refresh rotates the refresh token, exactly as for web
device sessions; the client must store the new one.

The tenant hint for sign-in and refresh is still `X-OriginUrl`. A native client
sends the web origin of its tenant (for example `http://localhost:3000` in
development).

## Realtime endpoints

The speaking and voice WebSocket endpoints authenticate with a short-lived ticket
and check `Origin` against `Cors:AllowedOrigins`. A native client sets the
`Origin` header on its WebSocket to its tenant origin. The ticket remains the
security boundary; no change was needed.

## Validation

`tests/Lumora.Language.Tests/MobileAuthContractTests.cs` covers the opt-in
rules and refresh-token sources. Live sign-in, refresh rotation and device
revocation from a device build are still to be verified against a running API.
