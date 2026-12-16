# Private NuGet package releases

The solution releases these five library projects together to GitHub Packages:

- `Lumora.Core.Domain`
- `Lumora.Core.Application`
- `Lumora.Core.Infrastructure`
- `Lumora.Core.Api`
- `Lumora.Core.Functions`

Tests are not packed. The feed URL is
`https://nuget.pkg.github.com/<OWNER>/index.json`. Package metadata links each
package to the GitHub repository so it can inherit the repository's access
permissions; a newly published GitHub package defaults to private.

## Versioning and release

The release workflow targets `main` and uses `semantic-release` with
Conventional Commits:

- `feat:` increments the minor version.
- `fix:` and `perf:` increment the patch version.
- A breaking change increments the major version.
- Other commit types do not create a release by default.

Each release uses one version for all five packages, creates a `vX.Y.Z` GitHub
release with the notes, and publishes the `.nupkg` files using the workflow's `GITHUB_TOKEN`. The
workflow requires `contents: write` and `packages: write`; no registry token is
stored in this repository.

Changes reach `main` only through pull requests: work branch -> `develop` ->
`staging` -> `main` (the `lumora-main` ruleset requires a pull request and the
checks). The release therefore pushes nothing to `main` (2026-12-16): the
version is passed to `dotnet pack` and written into `Directory.Build.props` only
in the release job's checkout, the tag records the released version, and the
notes are on the GitHub Release. The version in the committed
`Directory.Build.props` stays at the last committed value; `CHANGELOG.md` keeps
the history up to 1.2.0.

The `develop-ci.yml` and `main-pr-ci.yml` workflows call the shared
`checks.yml`: its `checks / Build` job restores, format-checks, builds and scans
for leaked secrets, and its `checks / Tests` job runs every test, including the
release tooling's. The `main-release.yml` workflow
repeats those checks, validates package contents, and then performs a release
when `semantic-release` finds releasable commits.

`package.json` is private and exists only to pin and run the Node-based
`semantic-release` tooling; it does not publish an npm package. NuGet packages
are created with `dotnet pack`.

## Private dependency access

Core restores private `Lumora.AI.Platform.*` and
`Lumora.Identity.Platform.*` dependencies from GitHub Packages. The workflows
use an Actions secret named `GH_PACKAGES_TOKEN` when provided, otherwise they
pass `GITHUB_TOKEN` to NuGet under that name; the workflows request
`packages: read`. Grant the `lumora-core-platform` repository Actions access to
those packages, or provide `GH_PACKAGES_TOKEN` with `read:packages` access if
repository-scoped access is unavailable.

Consumers need access to these Core packages and an authenticated NuGet source.
For private packages in another repository, grant the consuming repository
access or use a GitHub personal access token (classic) with `read:packages`.
Keep credentials in the consuming environment or user-level NuGet
configuration; never commit them.

## First release

Before the first release, confirm GitHub Actions is enabled, `main` is the
release branch, the workflow token can write packages and release metadata, and
the release flow above (the release pushes only its tag). Review package contents and repository visibility. This setup does not
publish a package until the release workflow runs on `main` and
`semantic-release` finds releasable commits; never publish to a public feed.
