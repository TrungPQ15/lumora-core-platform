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
5. **Database**: the migration `AgentChannels` adds the three tables and the two permissions:
   - Ads: applied locally.
   - Language: created, not applied.
   - Regenerate the prod schema script.

## Tests

- `tests/Lumora.Core.Tests/ChannelServiceTests.cs`: connect, webhooks, signature, the reply worker, handoff, inbox,
  and the 24-hour window.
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
