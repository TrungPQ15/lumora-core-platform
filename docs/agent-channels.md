# Messaging channels and the customer inbox

Status: built 2026-12-07 for the first production release. An agent answers customers on **Telegram** and
**Facebook Messenger**, and hands a conversation to a person when needed. Zalo OA is left out on purpose: its API
needs a paid OA plan.

## What a workspace gets

- **Agent › Channels** (`CAN_MANAGE_AGENT_CHANNELS`, Owner and Admin by default). Connect a Telegram bot (its
  BotFather token) or a Facebook Page (its Page id and Page access token). From the same tab you can pause a channel,
  remove it, or choose the department its handoffs go to.
- **Customer inbox** at `/inbox` (`CAN_USE_CUSTOMER_INBOX`, Owner and Admin by default; give it to support roles). Its
  views are "Needs a person", "Agent answering", "Closed" and "All". Staff can reply, take a conversation over, give it
  back to the agent, or close it.
- **Bell notification** when a conversation needs a person. It goes to the channel's handoff department (members with
  the inbox permission), or to everyone with the inbox permission. People are told once per wait, not once per message.

## Connect links

Added 2026-12-10, because asking a customer for their Page access token rarely works. The admin opens the agent ›
**Channels** › Messenger › **Create a connect link** and sends the link. The customer:

1. Opens `/connect/messenger?token=…` (no Lumora account). The page shows the workspace and the agent and changes
   nothing.
2. Selects **Continue with Facebook**, signs in and gives Lumora access to their Pages.
3. Comes back to `/connect/messenger/callback`, picks **one** Page from the list (search, up to `ConnectMaxPages`) and
   confirms. Lumora reads the Page token, subscribes the Page to the webhook and attaches it to the agent.

The admin who made the link gets a bell notification (kind `channelConnected`) that opens the agent's Channels tab.
Pasting a token still works.

### Rules

- **One Messenger Page per agent**, for links and for pasting. The agent is locked (a PostgreSQL advisory lock) while
  the rule is checked and the Page saved; there is no unique index. Telegram is unchanged.
- **Reconnecting**: when the agent already has a Page, a link only accepts that Page and replaces its token; its
  conversations, handoff department and on/off state stay. Pasting the same Page for the same agent does the same.
  Another Page gives `CHANNEL_PAGE_MISMATCH` (link) or `CHANNEL_AGENT_HAS_PAGE` (paste).
- A Page that answers for another agent gives `CHANNEL_ALREADY_CONNECTED`, without saying which agent or workspace.
- A link is single-use, lasts `ConnectLinkHours` (72), and can be revoked. Each agent has at most one active link: a
  new link revokes the old one, and expired or revoked links are deleted at the same time (no background job). A link
  is marked used only when a Page is connected, in the same transaction, and only while it is still unused, so a
  Facebook error or a cancelled sign-in leaves it usable.
- The channel's owner is the admin who made the link. When the link is used, Lumora checks again that this person is
  still an active member allowed to manage channels and that the agent is not archived. Every unusable link gets the
  same answer, `CHANNEL_LINK_INVALID`.

### Security

- Only the SHA-256 of the link's token (32 random bytes, base64url) is stored. The address is shown once.
- The public endpoints are POSTs with the token in the body. They are anonymous, `no-store`, and limited by the
  `channelConnect` policy (30 per minute per IP, `RateLimits:channelConnect:PermitLimit`).
- The Facebook `state` and the Page `selection` are sealed with Data Protection and carry a purpose, the link id and
  an expiry (`ConnectSignInMinutes`, 15). The long-lived user token travels only inside the sealed selection. Page
  tokens are read again on `/select` and never returned.
- The redirect URI is fixed: `{PublicWebBaseUrl}/connect/messenger/callback`. Pages are read with
  `/me/accounts?fields=id,name,tasks`, following `paging.cursors.after` on an address Lumora builds itself, never
  Facebook's `next` link.
- A Page needs the `MESSAGING` and `MODERATE` tasks; others are listed with a reason (`missingTasks`,
  `notReconnectPage`, `alreadyConnected`) and cannot be chosen.
- If saving fails after a new Page was subscribed, the Page is unsubscribed, except when it answers for an agent.
- The HTTP client has no request logging; only the HTTP status and Facebook's error code are logged. Audit entries
  (`ChannelConnectLinkCreated`, `ChannelConnectLinkRevoked`, `ChannelConnectedByLink`) hold no token.

### API

| Who | Call | Answer |
| --- | --- | --- |
| Admin (`CAN_MANAGE_AGENT_CHANNELS`) | `POST api/agents/{agentId}/channels/connect-links` | `{ id, url, expiresAt }` |
| Admin | `GET api/agents/{agentId}/channels/connect-links` | The active link, if any, without its address |
| Admin | `DELETE api/agents/{agentId}/channels/connect-links/{linkId}` | Revoked |
| Customer | `POST api/channels/messenger/connect/describe` `{ token }` | Workspace, agent, expiry, Page to reconnect |
| Customer | `POST …/start` `{ token }` | `authorizeUrl` for Facebook's dialog |
| Customer | `POST …/complete` `{ token, code, state }` | Sealed `selection` and the Pages |
| Customer | `POST …/select` `{ token, selection, pageId }` | The connected Page's name |

New errors: `CHANNEL_LINK_INVALID`, `CHANNEL_LINK_NOT_CONFIGURED`, `CHANNEL_CONNECT_EXPIRED`, `CHANNEL_FACEBOOK_FAILED`,
`CHANNEL_NO_PAGES`, `CHANNEL_PAGE_NOT_ALLOWED`, `CHANNEL_PAGE_MISMATCH`, `CHANNEL_AGENT_HAS_PAGE`.

### Settings (`Channels` section)

| Setting | Default | Use |
| --- | --- | --- |
| `MessengerAppId` | none | The Meta app's id. Links are offered only when it is set (with the app secret and verify token). |
| `MessengerLoginConfigId` | none | The "Facebook Login for Business" configuration. Without it, `MessengerLoginScopes` are asked. |
| `MessengerLoginScopes` | `pages_show_list,pages_manage_metadata,pages_messaging` | |
| `FacebookDialogBaseUrl` | `https://www.facebook.com` | Changed only for tests against a fake Facebook. |
| `PublicWebBaseUrl` | `Email:PublicWebBaseUrl` | The web app's address, for the link and the redirect URI. |
| `ConnectLinkHours` | 72 | |
| `ConnectSignInMinutes` | 15 | |
| `ConnectMaxPages` | 500 | |

`GET api/channels/setup` also returns `messengerConnectLinkAvailable` and `messengerRedirectUri`. The app secret is
`MessengerAppSecret`, shared with the webhook; the sign-in app of `ExternalAuth` is not used. `GraphApiVersion` is now
`v26.0` (v21.0 stops working in January 2027).

### Not tested against Facebook

The tests use a fake Graph API. A real sign-in with "Facebook Login for Business", a Business Manager account with many
Pages, and App Review were not run.

## How a message flows

1. The app calls the webhook:
   - Telegram: `POST /api/channels/telegram/{channelId}`, checked against the bot's secret token.
   - Messenger: `POST /api/channels/messenger`, checked against the `X-Hub-Signature-256` HMAC made with the app secret.
2. The API stores the message (a resend is stored once) and returns at once.
3. If the conversation is with the agent, the saved row announces the `channel-replies` queue (background work, no
   polling).
4. The reply worker claims the conversation and runs the agent once. It sends the agent's answer through the app.
5. The **agent itself** decides when a person is needed. When the customer asks for one in any wording or language,
   is upset, or the agent cannot help, it ends its answer with `[[HANDOFF]]`. There is no keyword list: the model
   understands the request better than a fixed list would (2026-12-07). The conversation also moves to a person when
   the agent cannot answer at all: no model, the owner's AI allowance is used up, the owner lost access, the agent is
   archived, a model error, or 3 failed tries.
6. **Replies from the Page itself.** Every message Lumora sends through a Page carries the metadata `lumora`. When
   someone answers in the Page's own inbox (Meta Business Suite), Meta echoes that message without the tag. Lumora then
   adds it to the history as a staff message and moves the conversation to "with a person", so the agent stops
   answering over them.
7. While a person handles a conversation, the agent stays silent. A staff reply takes the conversation over.
   "Give back to the agent" lets the agent answer the next message. A closed conversation reopens for the agent when the
   customer writes again.

## Safety decisions

- The customer is an outsider. On a channel the agent gets only `knowledge.search` and `web.search`. It never gets
  ontology objects, actions, files, plugins or memory, so a crafted message cannot pull internal data or trigger a
  write.
- The run uses the access and AI allowance of the person who connected the channel (the owner). Usage is recorded as
  feature `agentChannel`, so it shows on Statistics and counts against that person's plan.
- No provider conversation is kept: each reply sends the recent messages (up to 20, about 12,000 characters) and deletes
  the provider conversation afterwards.
- Tokens are protected with Data Protection and never returned. Telegram tokens travel in the request path, so the HTTP
  client's request logging is removed. Graph calls use the `Authorization` header.
- The webhooks are anonymous by necessity. Each one is authenticated by the app's secret, limited to 256 KB, and kept
  open during maintenance so no message is lost.
- Messenger allows replies for 24 hours after the customer's last message. The inbox shows this, and the server refuses
  replies after the window.
- Answers are sent as plain text. Citation labels and Markdown are removed, and a reply is cut at 2,000 characters.

## Production setup (owner)

1. **Service Bus**: create the queue `channel-replies`, in the same way as the other queues.
2. **Settings** (Key Vault, `--` for `:`):
   - `Channels--PublicApiBaseUrl`: the API's public HTTPS address. Without it, `Email:PublicApiBaseUrl` is used.
   - `Channels--MessengerAppSecret` and `Channels--MessengerVerifyToken`: only when Messenger is used.
3. **Telegram** needs nothing more. Connecting a bot calls `setWebhook` with the API's public HTTPS address; Telegram
   refuses `http://` and `localhost`.
4. **Messenger**:
   - Create a Meta app (type Business) and add Messenger.
   - Set its webhook to `https://<api>/api/channels/messenger` with the same verify token.
   - Subscribe to `messages`, `messaging_postbacks` and `message_echoes`.
   - Using it with customers who are not app testers needs Meta's App Review for `pages_messaging`, and business
     verification. Allow days for this.
5. **Connect links**: see the settings above, add the redirect URI to the Meta app, and create the "Facebook Login for
   Business" configuration.
6. **Database**: the migration `AgentChannels` adds the three tables and the two permissions; `ChannelConnectLinks` adds
   the links table:
   - Ads: applied locally.
   - Language: created, not applied.
   - Regenerate the prod schema script.

## Tests

- `tests/Lumora.Core.Tests/ChannelServiceTests.cs`: connect, webhooks, signature, the reply worker, handoff, inbox,
  and the 24-hour window.
- `tests/Lumora.Core.Tests/ChannelConnectLinkTests.cs`: connect links (hash only, one answer for unusable links,
  revoking, tenant isolation, sealed state and selection, paging to 250 Pages and the cap, reconnecting, one Page per
  agent, two people finishing at once) and the Graph client against a fake handler.
- `dev-tools/e2e/lumora-ads/channels/channels-e2e.mjs`: live UI and API, against `fake-apps.py`, which stands in for
  Telegram and the Graph API.

A real agent answer was not run live: the local database has no model deployment. The reply path is covered with a
fake responder.

## Next ideas (not built)

1. **Website chat widget.** A script the workspace pastes into its own site. Free, no app review, same inbox and
   handoff.
2. **Quick replies and saved answers** for staff, and the agent's own suggested reply that a person edits before
   sending.
3. **Business hours.** Outside them, the agent answers and promises a reply, and handoffs wait for the morning.
4. **Customer profile in the inbox**: earlier conversations, and the customer's records from the ontology (orders,
   rentals) shown to staff only.
5. **Lead capture.** The agent fills a form (name, phone, need) through a dedicated action, saved as an ontology object
   for sales.
6. **Satisfaction rating** after a conversation closes, and channel figures on Statistics (handoff rate, first reply
   time).
7. **Images from customers.** A photo of a damaged bike is passed to the agent, which can read images.
8. **More channels**:
   - Instagram DM through the same Meta app.
   - WhatsApp Cloud API: customer-initiated service messages are free.
   - Zalo OA, if a paid OA plan becomes worth it.
9. **Retention**: customer conversations in Settings › Retention, deleted after a chosen period.
