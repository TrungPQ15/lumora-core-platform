# Foundry realtime voice chat

## Goal

Use a preconfigured Microsoft Foundry Voice Agent for low-latency, two-way
voice conversation in Lumora chat. Keep provider credentials server-side and
retain the existing authenticated, tenant-scoped chat history and permissions.
The Foundry portal screenshot is a behavior reference; exact visual and audio
parity depends on the configured model, voice, browser, network, and device.

## Audit status

Audit date: 2026-10-28.

**Not ready to claim Microsoft Learn parity or Playground/ChatGPT-level quality.**
This implementation is Lumora's authenticated browser voice client for an
existing Foundry voice agent. It is not the Foundry Playground, Preview web app,
agent-creation flow, or telephony integration. Checked items below mean code or
automated-test evidence exists; they do not mean live Foundry/device acceptance.

Latest live run (2026-10-28, local API and web against the real Foundry
project, synthetic microphone): connect, readiness, the agent's greeting, a
spoken question with user and assistant transcripts, End (close 1000), and the
persisted Lumora conversation all worked for Lumora agent `heroic-agent-voice`
bound to Foundry voice agent `agent-voice`. Interruption (truncate + interrupt)
and a second turn were verified earlier the same way against `lumora-voice`.
Real microphones/devices and a Playground comparison are not tested.

Test agent: `agent-voice` v1 was created through the Foundry API at the user's
request (managed `gpt-5-mini`; instructions copied from `heroic-agent-voice`
plus a short voice-style paragraph; LLM-generated introduction greeting; audio
and voice settings copied from `lumora-voice`). Edit or delete it in Foundry;
Lumora does not manage it.

## Completed in code

- [x] Add provider-neutral realtime voice session contracts to the AI platform.
- [x] Use the documented .NET `ProjectsRealtimeClient` adapter path for the
  Foundry voice endpoint. Keep model, voice, VAD, greeting, and other definition
  settings owned by the saved Foundry agent; the client does not send
  `session.update`.
- [x] Stream mono PCM16 audio at 24 kHz, map streamed audio/transcript events,
  cancel responses, clear local playback on barge-in, and request provider
  output truncation. The actual recognition, VAD, and voice quality still come
  from the saved Foundry definition and require live verification.
- [x] Add adapter guard tests and register the runtime in the backend.
- [x] Allow an authorized agent provisioning request to bind a pre-existing
  Foundry voice-agent name and optional version; validate the voice mapping and
  preserve it during knowledge-store provisioning.
- [x] Add an Application-owned workflow that verifies the tenant-scoped agent,
  ready binding, voice mode, and provider agent mapping before opening Foundry.
- [x] Add an authenticated HTTP ticket endpoint and WebSocket relay. The
  256-bit ticket is single-use, expires after 60 seconds, is sent in the first
  WebSocket frame (never a URL), and is bound to the user, tenant, and agent.
- [x] Check WebSocket Origin against the configured allowlist, recheck active
  membership, cap concurrent sessions and frame sizes, and support cancellation
  and output truncation.
- [x] Read the conversation ID from the root of `session.created` (live-verified;
  falls back to `Session.Patch`), emit Lumora readiness only after both
  `session.created` and `session.updated`, and persist the Lumora session
  before readiness. Keep `conversation.created` as a confirmed fallback and
  ignore it when it repeats the same ID. SDK-fixture and Application workflow
  tests cover the mapping, readiness gate, and persistence order.
- [x] Persist confirmed user transcripts and assistant transcripts only after
  completed responses, using the provider-confirmed conversation ID.
- [x] Replace browser speech recognition/synthesis with AudioWorklet PCM16
  capture, queued audio playback, server-VAD barge-in, local buffer clearing,
  truncation, mute, retry, exit, and translated consent/status controls.
- [x] Add app management UI and SDK support for selecting Text/Voice mode and
  mapping an existing Foundry voice agent name and optional version.
- [x] Explain in the management UI that an empty version uses Foundry's active
  version and that repeatable tests should pin the tested version.
- [x] Disclose that Lumora saves confirmed transcripts and Foundry may store
  conversation audio when the saved agent's `store` setting enables it.

## Microsoft Learn crosswalk

| Article | Audit status for this browser feature |
| --- | --- |
| [Quickstart: Create a voice-based prompt agent](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/prompt-voice-agent) | Partial. Live-verified with a synthetic microphone: session-created conversation ID, `session.updated` readiness gate, greeting before the first turn, PCM streaming, transcripts, and End. Real-device behavior is not verified. |
| [Configure a voice agent](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/configure-voice-agent) | Partial. Lumora correctly leaves the definition authoritative. The selected agent's version, greeting, input transcription, output modalities, voice, and turn detection must be checked in Foundry. |
| [Send image input to a voice agent](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/send-image-input-to-voice-agent) | Not implemented in voice mode. The chat composer disables attachments while voice is active; current acceptance is audio-only. |
| [Use a subagent in a Voice-based agent](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/use-subagent-voice-first-agent) | Conditional. Foundry-configured subagents are service-side behavior and have not been tested here. Lumora does not execute native client-side function tools; do not use those in the test agent until that event loop is implemented. |
| [Integrate telephony channels with a voice agent](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/voice-agent-telephony-channels) | Out of scope. This feature is the Lumora browser channel, not Teams Phone extensibility or Twilio. |
| [Best practices for voice-based agents](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/voice-agent-best-practice) | Partial. Authentication, consent, interruption cleanup, and explicit failure UI exist. Speech design, recognition edge cases, handoff, latency, release, and device guidance are not live-validated. |
| [Optimize voice agent instructions](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/optimize-voice-agent-instructions) | Foundry-side task. Lumora does not edit or optimize the saved prompt. The test agent needs short spoken instructions, a deliberate greeting, tool-failure wording, and an end-of-conversation policy where applicable. |
| [Voice agent tracing, monitoring, and evaluation](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/voice-agent-observability) | Partial. Provider failures have safe structured logs. Foundry trace availability, time-to-first-audio, barge-in metrics, evaluation, content-capture access, and retention are not verified or integrated into Lumora reporting. |
| [Pricing for voice-based agents](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/voice-agent-pricing) | Partial. Storage is disclosed; Lumora does not reconcile voice-token usage or estimated cost. Foundry `store` defaults to false and is separate from Lumora transcript persistence. |
| [Publish and share a voice-based agent](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/voice-agent-channels-publish) | Partial. Lumora has its own authenticated channel, not Foundry's Preview web app or phone publishing. Version override is supported but optional; pin the exact tested version for acceptance. |
| [Migrate from Voice Live with Foundry Agent Service](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/migrate-from-voice-live) | Reviewed and applied: `ProjectsRealtimeClient`, conversation ID from `session.created`, microphone input only after `session.updated`, and the greeting streamed as its own response and persisted as an assistant message. |

The Learn pages are not one identical client recipe: the .NET Azure sample uses
`ProjectsRealtimeClient` and OpenAI realtime update types, while the quickstart
and migration text describe `session.created.conversation_id` and require
waiting for `session.updated` before microphone input. This adapter follows the
latter: the live payload carries `conversation_id` on the `session.created`
root, which the SDK exposes only through `Patch`, and Lumora signals readiness
after both events. Observed order: `session.created`, `session.updated`,
`response.created`, greeting audio and transcript, `response.done`.

## Must resolve before acceptance

- [x] Implement the documented `session.created.conversation_id` extraction
  from the installed .NET SDK's JSON patch and cover it with a deterministic
  event fixture. Keep `conversation.created` as a confirmed-ID fallback; never
  substitute a session ID.
- [x] Confirm the live Foundry `session.created` payload carries the
  conversation ID (root field). Foundry-side read-back is not exercised because
  `store` is off.
- [ ] Greeting contract: live-verified that the configured greeting (template or
  LLM-generated) streams automatically right after readiness and finished
  before the caller turn in the synthetic run. Still test a real caller
  speaking over the greeting.
- [ ] Pin and record an immutable Foundry agent version for the test. The app
  explains the active-version fallback, but the selected Foundry version still
  has to be provided for this specific test.
- [ ] Confirm the saved definition's model and voice are compatible, input
  transcription is enabled if caller transcripts are expected, output audio and
  transcript modalities are available, and audio formats match mono PCM16 at
  24 kHz. No application session override should replace these settings.
- [ ] Confirm the selected agent does not require client-executed function
  tools. Foundry-side toolbox/MCP/subagent behavior is conditional and must be
  exercised with the exact saved version.
- [ ] Compare the same version in Playground and Lumora: greeting, short turn,
  long pause, user interruption at the start/middle/end of speech, transcript,
  audio playback, tool failure if applicable, and clean session exit. Record
  time-to-first-audio and interruption behavior instead of claiming parity.
- [ ] Test microphone permission, device changes, autoplay, headset/speaker
  echo, quiet/noisy speech, mobile backgrounding, poor network, reconnect, and
  navigation on the supported browsers/devices.

## Deferred beyond browser acceptance

- [ ] Run real-microphone sessions on target devices and verify version
  override and tool behavior with the exact saved agent. The 2026-10-28 run
  used a synthetic microphone and covered greeting, transcripts, audio format,
  interruption, and End.
- [ ] Add app-side usage/cost reconciliation and voice trace correlation; the
  current persisted messages do not contain provider audio-token usage.
- [ ] Support client-executed Foundry function tools if the selected voice agent
  requires them. Server-side toolbox/MCP/subagent behavior remains managed by
  Foundry and still needs scenario tests.
- [ ] Replace the in-process ticket store with a shared distributed one-time
  store or guarantee sticky routing before deploying multiple API instances.
- [ ] Add image input during voice sessions if that article is part of product
  acceptance. It is not part of the current audio-only test scope.

## Acceptance constraints

- Do not pass bearer tokens in WebSocket URLs. The browser uses its existing
  authenticated cookie for the upgrade and an opaque short-lived one-use ticket
  for tenant binding. The ticket store is currently per-process.
- Normal CORS does not protect WebSocket upgrades; validate the `Origin` header
  against the configured allowlist before accepting a connection.
- Do not create Azure resources, database migrations, or apply database changes
  as part of implementation unless separately authorized.
- Foundry conversation storage remains controlled by the saved agent's `store`
  setting. Lumora transcript persistence is independent; Foundry may also store
  audio when enabled, as disclosed before microphone access.
- Foundry voice agents and related capabilities are preview. Review the current
  support, security, compliance, region, and pricing limitations before release.
- Do not modify or run the reference samples under `csharp/`.
- Persona ownership: a voice session runs the bound Foundry agent's own
  instructions, model, voice, and greeting. The Lumora agent's Instructions
  field is not sent, and clients cannot override instructions per session. Bind
  each Lumora voice agent to a Foundry voice agent with the intended persona;
  binding `heroic-agent-voice` to the teacher agent `lumora-voice` made it greet
  as a teacher.
- Validation in this audit: Foundry adapter tests 23/23, application voice
  workflow tests 2/2, web tests 55/55, and web lint/typecheck pass, plus the
  live synthetic-microphone browser run above. The full backend suite was
  previously 204/205 because of an unrelated Development logging-threshold test
  failure; it was not rerun here.
- Automated tests do not establish live Foundry behavior, microphone/device
  quality, trace availability, latency, or Playground parity. Do not claim full
  parity until those acceptance checks pass.