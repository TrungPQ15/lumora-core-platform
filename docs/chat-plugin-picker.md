# Picking plugins in the chat

Source: the owner on 2026-11-27. They wanted an "@ Plugin" button next to file upload in the chat box, like the one in
Codex. It lists the plugins the agent can use. If a plugin is not connected yet, choosing it opens the place where it is
connected.

Status: **built (2026-11-27)**; tested end to end locally. No model call was made.

## Decisions

- **CP-D1: the picker lists the agent's plugins only.** These are the enabled connectors in the agent's setup, in the
  order of that setup. The button is hidden when the agent has none.
- **CP-D2: a plugin is ready when nobody needs to sign in, or the person has already signed in.** Plugins with a
  per-person sign-in that has not been done show "Connect". Choosing one opens Settings › Plugins (`/settings?section=plugins`;
  it was `/settings?section=account#my-plugins` until 2026-11-28). Sign-in stays out of the chat (see the integrations rule: plugins are
  connected in Settings › Plugins).
- **CP-D3: picked plugins go with one message.** The agent is told which plugins were picked, so it uses them first.
  The picked list is cleared after sending. The picked names are stored on the message and shown as "@name" chips.
- **CP-D4: the server checks the pick.** At most 10 plugins. Each must belong to the agent and be ready; otherwise the
  request returns 400 (`AgentPickedPluginErrors.NotReady`).

## What was built

- Core:
  - `GET /api/agents/{agentId}/chat/plugins` (needs the Chat permission) returns `AgentChatPluginResponse`: id, name,
    publisher, icon, description, `needsSignIn`, `ready`. It comes from `IAgentPluginSignIn.ListForChatAsync`.
  - Send and stream take `pluginIds`. The picked names go into the user message `Metadata` as `{"plugins":[…]}`
    (`AgentChatMessagePlugins`). Messages return them as `plugins`.
  - `AgentRunInstructions.Compose` adds a "Plugins picked for this message" section.
  - No entity changed, so no migration is needed.
- AI SDK: `chatApi.listPlugins`, `agentChatPluginSchema`, `pluginIds` on the send request and `plugins` on messages.
- Web (`features/agentChat/components/chatPluginPicker.tsx`):
  - The "@ Plugin" button sits after "Attach files". Typing "@" at the start or after a space also opens the menu.
  - A ready plugin toggles with a tick. A plugin that is not ready shows a "Connect" badge. "Manage your plugins" is at
    the bottom.
  - Picked plugins show as chips above the box, each with a remove button.
  - The "Your plugins" section in Settings scrolls into view for `#my-plugins`.
  - 5 locales (`chat.plugins.*`).

## Results (2026-11-27)

Test runs: Core 926, Language 873, core web 255, language web 314, AI SDK 102, AI platform 153.

`dev-tools/e2e/chat-plugin-picker-live.mjs` passed 11/11:

- The menu lists the agent's plugins, with "Connect" on those not signed in.
- Picking a ready plugin shows its chip.
- Typing "@" opens the same list, and the "@" is not left in the message.
- The server refuses a plugin that is not ready (400).
- Choosing a plugin that is not connected opens Settings › Your plugins.

The chip's remove button was not tested end to end.

Screenshots: `dev-tools/e2e/chat-plugin-menu.png` and `dev-tools/e2e/chat-plugin-chip.png`.

## Follow-up (2026-11-28)

The owner reported two problems:

1. **The agent did not understand the pick.** With @skill-creator picked, "cái này dùng để làm gì vậy" ("what is this
   for?") got back "what do you mean by this?". The message's metadata held the pick. The model, however, had only
   received the plugin's name in one sentence of its instructions. Changes:
   - The message sent to the model now starts with the @names, as in Codex (`AgentRunInstructions.WithPickedPlugins`).
     The message saved and shown in the chat stays as the person typed it.
   - The "Plugins picked for this message" section lists each plugin with its description. It says that "this" or "it"
     means the picked plugin, so the agent must not ask what it refers to. It also says to load a picked skill with
     `skills_load` first and to use a picked service's tools.
   - The command carries `AgentPickedPlugin(Name, Description)` instead of names only.
2. **Plugins need a place of their own.** A section of Settings › Account was hard to notice.
   - A first try put a **Plugins** page in the main menu (`/plugins`). The owner wanted an area in the Settings menu
     instead, so that page and its menu entry were removed again.
   - Settings has a **Plugins** area under Personal (`/settings?section=plugins`, needs AGENT_CHAT). It shows "Your
     plugins" and "Always-allowed tools", which left Settings › Account.
   - These now all point to `/settings?section=plugins`:
     - the "@" picker's Connect;
     - the agent's "plugins to connect" link;
     - the 400 message;
     - the default return path after a plugin's sign-in.

Results: Core 926, Language 873, core web 255, language web 314. `chat-plugin-picker-live.mjs` passed 14/14: it now
also checks Settings › Plugins, that the main menu has no separate page, and that Account no longer has the panels
(`dev-tools/e2e/settings-plugins.png`).
Whether the agent now understands the pick needs a real chat; that needs a model call, which was left to the owner.
