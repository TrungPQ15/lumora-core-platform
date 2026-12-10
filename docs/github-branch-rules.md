# GitHub branch rules

Every Lumora repository protects its long-lived branches the same way. The rules are applied by
[`scripts/github/apply-branch-rules.sh`](../scripts/github/apply-branch-rules.sh), which creates or updates
one repository ruleset per branch (`lumora-develop`, `lumora-staging`, `lumora-main`).

## The release flow

| Repository kind | Flow |
| --- | --- |
| Libraries (`lumora-ui`, identity, AI and Core app kits and platforms, `lumora-ads-extension`) | work branch → `develop` → `main`, then `main` → `develop` |
| Products (`lumora-ads`, `lumora-ads-web`, `lumora-landing`) | work branch → `develop` → `staging` → `main`, then `main` → `develop` and `main` → `staging` |

The `branch-flow` workflow (`.github/workflows/branch-flow.yml` in each repository) fails a pull request that goes in
any other direction, for example a work branch straight into `main`, or `develop` into `main` in a product.

## The rules on each branch

- **No direct push.** Changes arrive only through a pull request. No approval is required, so a single owner can
  still merge their own pull request.
- **The merge button waits for CI/CD.** The pull request can be merged only when its required checks have passed:
  - the repository's CI checks (`checks / Build`, `checks / Tests`, or `Format, … secrets` in the AI repositories);
  - `Branch flow`;
  - on `main` of a product, also `deploy / Build, test, deploy and smoke test`: the staging deploy of the same commit.
- **No force push and no deletion** of `develop`, `staging` or `main`.
- **Merge methods.** `develop` accepts merge or squash; `staging` and `main` accept merge commits only, so promotions
  and merge-backs keep both histories.
- **Release workflows** (GitHub Actions) may push to `staging` and `main`: library releases commit the changelog and
  version to `main`, and releases push tags.

## Applying the rules

The rulesets can be created now. On a private repository of a free personal account GitHub keeps them but does not
enforce them ("won't be enforced on this private repository until you move to GitHub Team organization account");
they start to apply on their own once the repository moves to a GitHub Team organization or the plan is upgraded.

```bash
bash scripts/github/apply-branch-rules.sh --dry-run   # shows what each ruleset will contain
bash scripts/github/apply-branch-rules.sh
```

The same rulesets are in [`scripts/github/rulesets`](../scripts/github/rulesets), one file per repository and branch,
for creating them by hand: in each repository, Settings › Rules › Rulesets › New ruleset ▾ › Import a ruleset, then pick
that repository's files. After changing the script, regenerate them with `--export`.

Run it again whenever a repository's CI check names change. Automatic deletion of merged head branches is already on
in every repository (Settings › General › Pull Requests).
