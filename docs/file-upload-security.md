# File upload and outbound call safety

Status: audit of 2026-12-06 against a common upload checklist (server decides type and size from the bytes; storage
names come from the server; short-lived single-blob links issued only after authorization; user files never run in
the app's origin; zip, XML and URL fetching bounded). New upload or file-serving code follows the rules below.

## Rules

1. **The server decides the type.** Check the extension against an allowlist and the bytes against the type
   (`ChatAttachmentRules.ValidContent`, `BrandingImages.Detect`). Never store a Content-Type only because the
   browser sent it.
2. **Size is checked on the real bytes**, with `RequestSizeLimit` / `RequestFormLimits` on multipart endpoints and a
   bounded read in the service.
3. **Storage names come from the server** (`FilePaths`, `BrandingImages.*Path`): tenant first, then a generated id.
   File names are only display values (`SafeFileNameSanitizer`, no control characters or slashes).
4. **Direct uploads use a write-only link for one blob** (`BlobSasPermissions.Create`, HTTPS, minutes), and the file is
   verified (size, type, bytes) before anything uses it. No read or list links are handed to browsers.
5. **Files go back through the API** after the owner check, with `Cache-Control: private, no-store` and
   `X-Content-Type-Options: nosniff`. In the web, only JPEG, PNG and WebP are shown in the page (`<img>`); every other
   file is saved with a neutral `application/octet-stream` blob, never opened as a page of the app. HTML previews
   (email templates, layout, campaigns) are in `<iframe sandbox="">`.
6. **Archives**: entry count, per-file and total unpacked size, no `..` paths, and never read more than an entry
   declares (`SkillPackageParser.ReadAtMost`). Office readers in the AI platform keep an unpacked-byte budget and
   prohibit DTDs.
7. **Server calls to addresses people type** (MCP plugins and their OAuth, ontology integrations) use
   `PublicNetworkHandler`: the host is resolved at connect time and refused unless every address is public
   (`NetworkAddresses.IsPublic`: no loopback, private, link-local or metadata addresses, IPv4-mapped IPv6 included).
   No redirects, no cookies. Development allows private networks for local test servers. GitHub skill import only
   calls fixed GitHub hosts.

## Findings and fixes (2026-12-06)

| Area | Finding | Change |
|---|---|---|
| Agent knowledge files | The browser's Content-Type was trusted; no extension or byte check | `AgentKnowledgeFileCommandService.MatchesContent`: extension must match the type, bytes must be that type |
| Skill archive import | The declared uncompressed size of an entry was trusted (zip bomb) | Bounded read, refuses an entry larger than it declares |
| MCP plugins, ontology integrations | Address checked as text only, so a public name could resolve to a private IP (DNS rebinding, metadata service) | Connect-time check in `PublicNetworkHandler`; one shared `NetworkAddresses.IsPublic` |
| Chat file download (web) | Saved files kept their real type on a same-origin `blob:` link | Saved with `application/octet-stream`; images still previewed |
| Photo metadata (2026-12-07) | Avatars (served without sign-in), logos and chat and group images kept their EXIF: GPS position, camera, capture time | `ImageMetadata.Strip` removes EXIF, XMP, IPTC, comments and PNG text chunks without re-encoding; the ICC colour profile and the JPEG rotation (rewritten as the only EXIF field) stay. Chat and group images are replaced in storage at verification, only if the blob still has the verified ETag |

Checked and fine: chat and group attachments (allowlist, size, magic bytes, single-blob create-only link, verify
before use), logo and avatar (signature detection, 1 MB, server names, `nosniff`), ontology source and model files
(byte checks, `.ttl`, limits), email previews (sandboxed iframes), code block rendering (Shiki escapes, Mermaid
strict mode), GitHub skill import (fixed hosts).

## Not done

- PNG and WebP photos lose their rotation with the rest of their EXIF (phones save photos as JPEG or HEIC; HEIC is
  not accepted).

- No malware scanning of uploaded files.
- Delivered files (code interpreter output) keep the provider's type; they are only ever saved, never opened in the
  page.

Tests: `tests/Lumora.Core.Tests/UploadSafetyTests.cs`, `ImageMetadataTests.cs`; live check with real ImageIO photos in
`dev-tools/e2e/lumora-ads/exif/avatar-exif.mjs`.
