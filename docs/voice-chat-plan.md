# Voice conversations with an agent

## Decision (2026-12-19)

A voice conversation runs the Lumora agent itself. Nothing is set up at the
provider for it: no Foundry voice agent, no voice binding and no separate
prices per agent.

The first version (2026-10-28) bound each Lumora agent to a voice agent that
someone created by hand in the Foundry portal. That design had four problems:

- The voice agent had its own instructions, model and voice. The Lumora agent's
  instructions, ontology context, knowledge, memory and skills were not used, so
  the same agent answered differently by voice and by text.
- Every agent needed a second agent at the provider, kept in step by hand, with
  its own prices entered on the binding.
- The chat showed the voice button for every agent, and most agents failed with
  an error because they had no voice binding.
- The consent text named Microsoft Foundry, which people using the app do not
  know.

## How it works

1. The chat asks `GET agents/{agentId}/chat/voice-availability` and shows the
   voice button only when it returns `available: true`. Voice is available when
   the model catalog has an enabled **RealtimeAudio** model and the agent needs
   no session inputs before it starts.
2. The browser gets a one-use ticket and opens the WebSocket. Its first frame is
   `{ "type": "Authenticate", "ticket": "...", "language": "vi" }`. The language
   is the app's language; Core maps it to a speech locale (`vi-VN`, `en-US`,
   `ja-JP`, `ko-KR`, `zh-CN`). An unknown language leaves recognition to detect
   it.
3. `AgentVoiceChatService` builds the agent's definition the same way as text
   chat: the latest published version, its instructions, the ontology pack,
   session preparation, memory and skills, composed by
   `AgentRunInstructions.Compose`, followed by short voice-style instructions
   (`AgentVoiceChatService.VoiceInstructions`).
4. Core offers the functions that answer at once and suit a conversation:
   `knowledge.search`, `objects.query`, `memory.update`, `skills.load` and
   `skills.read_file`. Functions that create files, propose actions, pause for a
   form, end with typed output or call connectors stay in text chat; the agent
   says so when asked.
5. The AI platform opens an Azure Voice Live session in model mode with the
   catalog model's deployment name, the instructions, the tools, a natural voice
   for the language, Azure speech recognition, server voice activity detection
   with interruption, noise suppression and echo cancellation.
6. When the model calls a function, Core runs it through
   `IOntologyFunctionRegistry` with the same tenant, user and agent scope as
   text chat, sends the result back (at most 20,000 characters), and starts the
   next response once the response that made the call has finished. The browser
   receives `ToolStarted` with the function's API name so it can show a status.
7. Core saves the conversation when the session is ready. Confirmed user
   transcripts are saved at once; assistant transcripts only after a completed
   response.

## Conversations and history

Voice Live keeps nothing after the session ends. The chat session stores the
marker `voice:<session id>` in `ProviderConversationId`
(`AgentVoiceConversations`). When the person continues the conversation in
text, the first turn creates a Foundry conversation that starts with the
transcript (up to the last 200 messages), and the marker is replaced by the new
conversation ID. Deleting a conversation that has only the marker calls no
provider.

## Models and cost

An admin adds the voice model in the model catalog with type **RealtimeAudio**
(shown as "Voice"). Its deployment name is the Voice Live model, for example
`gpt-realtime-mini`, `gpt-4o-mini-realtime-preview` or a text model that Voice
Live supports such as `gpt-5-mini`. The catalog entry needs text input and
output prices and audio input and output prices (USD per million tokens). A
reasoning effort may be set for reasoning models.

Each finished response records its tokens under the `agentVoice` usage key
with the catalog price (version `catalog:<input>/<cached>/<output>/a<audio
input>/<audio output>`). Voice counts against the plan's usage limits like
chat: a used-up allowance refuses the start, and a conversation ends after the
response that uses it up.

The two audio price columns on `AiModelDeployments` are new. Every product adds
a migration when it takes this Core version.

## Security

- The session runs with the API's managed identity on the Foundry resource. The
  Voice Live endpoint is the resource root of `MicrosoftFoundry:ProjectEndpoint`,
  or `MicrosoftFoundry:VoiceLiveEndpoint` when set. No key is stored.
- Bearer tokens are never put in WebSocket URLs. The upgrade uses the existing
  cookie, and the first frame carries a 256-bit ticket that is single-use,
  expires after 60 seconds and is bound to the user, tenant and agent.
- The API checks the WebSocket `Origin` against the allowlist, rechecks active
  membership, caps concurrent sessions and frame sizes, and supports
  cancellation and output truncation.
- Function calls run only for functions offered to the session; any other name
  is answered with an error result.

## Legacy fields

`AgentProviderBindingEntity.InteractionMode` and its voice price fields, and
the voice options of agent provisioning, are no longer used by voice chat. They
stay in the schema so no column is dropped; a later cleanup can remove them.

## Still to verify live

Automated tests use fakes. These need a run against the real resource on
staging:

- [ ] The managed identity can open a Voice Live session on the resource.
- [ ] The chosen model and voice work for each app language.
- [ ] A function call (knowledge search) is answered by voice from its result.
- [ ] Interrupting the agent while it speaks, a long pause and ending the
  conversation.
- [ ] Continuing a voice conversation in text keeps the context.
- [ ] Microphone permission, headset and speaker echo, noisy rooms, mobile
  browsers and a poor network.

## Deferred

- Replace the in-process ticket store with a shared one before running several
  API instances without sticky sessions.
- Image input during a voice conversation.
- Speech-to-text of the user's audio is billed by Azure separately and is not
  part of the recorded usage.
