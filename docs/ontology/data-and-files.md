# Data and files

> Status: chat attachment uploads, knowledge uploads, File Search ingestion,
> sandbox staging (Phase 2), and since Phase 6 the `Files` resource, workspace
> paths for new uploads, derived tables for workbooks, chat-to-knowledge
> promotion and staging reuse by content hash are **Existing**. Since Phase 7
> storage facts live only in `Files`, provider files are reused by content hash
> for knowledge too, sheet CSVs download, blobs carry index tags and files the
> code interpreter writes reach the chat (**Existing**). PDF and Word text
> extraction with a chat preview exists since Phase 8, and images open larger
> in chat (Phase 14). Storage lifecycle rules are **Target**; thumbnails and
> OCR are not planned (decided by the user, 2026-11-16).

Files are the most common raw data in Lumora. In the ontology they are
`File` objects (a system object type). Agents reach their content only
through functions such as `files.analyze` and `knowledge.search`.

## Upload flow

The browser uploads bytes directly to private Blob Storage with a short-lived,
create-only grant. The API never proxies file bytes for chat uploads.

```text
Client → POST  upload request (name, type, size)       → API creates pending record,
                                                         returns {id, uploadUrl, expiresAt}
Client → PUT   bytes to uploadUrl                       → Blob Storage
Client → POST  verify {id}                              → API checks size, MIME, signature,
                                                         pins ETag, marks Verified
Client → POST  chat message with fileIds                → runtime resolves files by ID
```

This is the existing chat and group attachment flow
(`/api/agents/{agentId}/chat/attachments`,
`/api/agent-groups/{groupId}/attachments`). Rules that stay:

- Grants are HTTPS, create-only, exact-blob scoped, and expire after five
  minutes. Uploads larger than the declared size fail at verify.
- Verify checks exact size and MIME and the content signature (strict UTF-8
  for text). Signature checks are not malware scanning.
- Messages carry file IDs only. Raw bytes, paths, and SAS URLs never enter
  message requests, metadata, logs, or traces.
- Reads go through an authenticated API that returns no public Blob URL.
- Unsent drafts are cleaned up; deletion marks records first, then removes
  blobs, and retries failures.

Existing since Phase 6 (expand step): one `Files` record holds the storage
facts of every new upload (purpose `ChatAttachment`, `GroupAttachment`,
`Knowledge` or `PackSource`, server SHA-256, blob name, status). Chat and group
attachments, knowledge files and pack sources keep their own tables and point
at the file through `FileId`; a file is released (blobs deleted, record marked
deleted) only when no live record uses it. A file attached in chat can be
promoted to agent knowledge by an explicit, permission-checked action without
copying bytes. The purpose tables keep only display facts (name, type, size)
and a required `FileId`; container, blob name, ETag and hash are on the file
(Phase 7 contract step; older rows were given their own `Files` rows).

## Blob layout

### Existing paths

```text
knowledge: tenant-{tenantId}/agents/{agentId}/sources/{knowledgeFileId}/original/{fileName}
chat:      {tenantId}/{userId}/{agentId}/chat/{sessionId|draft}/{attachmentId}
group:     {tenantId}/{userId}/groups/{groupId}/chat/{conversationId|draft}/{attachmentId}
```

Three conventions exist, and two embed `draft`, which cannot be corrected
after a session is created because blobs cannot be renamed.

### Target path

```text
container: private
tenants/{tenantId}/workspaces/{workspaceId}/files/{fileId}/original
tenants/{tenantId}/workspaces/{workspaceId}/files/{fileId}/derived/{kind}/{name}
```

- **Only immutable identifiers.** Ownership, purpose, and relations live in
  the database. Authorization always checks the database, never the path.
- **No content hash in the path.** With direct upload the server cannot
  trust a hash before the bytes exist. `ContentSha256` is a database column
  computed or verified server-side and used for de-duplication and caching.
- **No file name in the path.** Names can contain personal data and change.
  The display name is a database field; downloads set `Content-Disposition`.
- **No user, session, or `draft` segments.** A file can move between drafts,
  messages, and knowledge without moving bytes.
- **Derived artifacts** sit beside the original: `derived/text/content.md`
  (extracted text), `derived/tables/{sheet}.parquet` or `.csv` (parsed
  sheets), `derived/preview/thumbnail.jpg`.
- **Lifecycle** uses blob index tags (`purpose`, `state`) because Azure
  lifecycle rules match name prefixes from the start of the name, which here
  is the tenant. Files are tagged `state=available` when stored and
  `state=released` just before their bytes are deleted (Phase 7); the storage
  account's lifecycle rules are not configured yet.
- Path segments come from `BlobPathSegments` constants; no inline strings.
- Existing blobs are not moved. Records store their full `BlobName`, so old
  paths stay readable; only new uploads use the target layout.

`workspaces/{workspaceId}` is the agent's workspace for chat attachments and
knowledge, the pack's workspace for pack sources, and the tenant's default
workspace for group conversation files (Phase 6). Derived tables are written
for `.xlsx` files and download as CSV from a chat attachment. Since Phase 8
`.pdf` and `.docx` files get their extracted text as a `Text` artifact
(`derived/text/text.txt`, bounded, no OCR: scanned PDFs and CID fonts record
"no extractable text"); chat shows it as a text preview, and Word documents are
accepted as chat attachments (read through file analysis).

Retention (Phase 9): archiving an agent keeps its files (archiving is
reversible). When an administrator sets a number of days in Settings (per tenant since
Phase 14; 0 or unset: off), a worker releases the chat attachments and knowledge entries of agents archived
longer than that (provider copies removed, bytes released when no other record
uses them); conversations, runs and the agent remain.

## Knowledge ingestion (south)

Existing: an upload creates the agent's Foundry vector store on first use,
stores the blob, persists `AgentKnowledgeFile` and `IngestionJob`, and
publishes an `AiAgentFileIngestMessage` with identifiers only. The
`Lumora.Ads.AI.Functions` worker indexes the file in Foundry File Search.
Verify the worker's exact stages against source before documenting them as
complete.

Target: ingestion becomes the general south pipeline for files:

1. Extract text and tables into derived artifacts.
2. Index knowledge chunks (provider File Search today; custom index later).
3. For pack sources with a `File` binding, parse mapped sheets and tables
   into queryable rows.

Each stage is idempotent, keyed by tenant, file, content hash, and stage
version, and records its status so the UI shows real progress.

## Staging files for sandboxed analysis

`files.analyze` needs the files inside the sandbox (the Foundry code
interpreter's container).

Existing (Phase 2):

- Only verified attachments of the caller's own thread are staged: the
  current message's files first, then the thread's newest, at most 10.
- Each attachment is uploaded to the provider once; the provider file ID is
  cached on the attachment (`ProviderFileId`, `ProviderFileStagedAt`) and
  reused on later turns. A failed upload skips that file and the runtime
  tells the model it cannot be read.
- Each turn uses an automatic container with the staged file IDs; files
  appear under `/mnt/data` and the runtime lists their display names in its
  instructions.
- Excel (`.xlsx`) and CSV are read only this way and never inlined into the
  model input. PDF, TXT, Markdown and images are still inlined and also
  staged when `files.analyze` is selected.
- Deleting a chat, or the agent, deletes its staged provider files with the
  conversations.

Target:

- Existing (Phase 6): a provider file staged for a live attachment of the same
  agent with the same `ContentSha256` and type is reused across threads; it is
  deleted only when no live attachment uses it.
- Target: staging of agent-scope files (not only thread attachments).
- An app-controlled sandbox if data residency or cost requires it.

## Configuration

Existing configuration stays: `Storage:PrivateBlobConnectionString` (signing
credential must support SAS generation) and `ServiceBus:ConnectionString`.

Private files are read only through read-only SAS links that expire after five
minutes (`.../attachments/{id}/link`). Tenant logos and profile pictures are the
only public files (2026-12-08): with `Storage:PublicBlobConnectionString` set,
they are stored in the `public` container of a separate storage account
(anonymous read of single blobs, never listing) under `branding/`, and read from
`Storage:PublicBaseUrl` (the container URL by default, or a CDN such as Front
Door in front of it). A replaced logo stays so that emails already sent still
show it. The API uploads the default Lumora mark to
`branding/default/lumora-logo.png` at start-up; emails of a workspace without a
logo show it beside the name. The first upload creates the `public` container
(blob-level read) when it is missing. If the default mark then cannot be read
without a key (the account forbids anonymous access), the API logs
`ReadDefaultLogo` and keeps new images private until its next start. Without the
public settings, images stay in the private container and are served by the API
as before.
Containers, queues, and CORS rules are provisioned outside the application.
No file contents are placed in Service Bus messages.
