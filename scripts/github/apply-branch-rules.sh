#!/usr/bin/env bash
# Branch rules for every Lumora repository (docs/github-branch-rules.md). Run by the owner, on a machine where
# `gh auth login` was done with the owner's account:  bash scripts/github/apply-branch-rules.sh [--dry-run | --export]
# --export rewrites scripts/github/rulesets/<repository>/lumora-<branch>.json, the same rulesets as files that can be
# imported by hand (Settings > Rules > Rulesets > New ruleset > Import a ruleset).
#
# For each repository and each long-lived branch (develop, staging, main) it creates or updates the ruleset
# "lumora-<branch>":
#   - no direct push: changes arrive only through a pull request (0 approvals, so a single owner can still merge);
#   - the merge button is enabled only when the branch's CI checks and "Branch flow" have passed;
#   - no force push and no deletion;
#   - on main of a product (Ads, Ads web, landing), the head commit must also have passed the staging deploy.
# On a private repository of a free personal account GitHub keeps the rulesets but does not enforce them until the
# repository moves to a GitHub Team organization (or the plan is upgraded); they then apply without running this again.
set -euo pipefail
OWNER=TrungPQ15
DRY_RUN=${1:-}
# GitHub Actions (app id 15368): release workflows push the release commit and tags to main.
ACTIONS_APP=15368

LIBRARY="checks / Build|checks / Tests"
REPOS="lumora-ui lumora-identity-appkit lumora-identity-platform lumora-ai-appkit lumora-ai-platform lumora-core-platform
  lumora-core-appkit lumora-ads lumora-ads-web lumora-landing lumora-ads-extension"
checks_for() { # the CI checks of a repository's pull requests (bash 3 compatible: no associative arrays)
  case "$1" in
    lumora-ui | lumora-ads-extension) echo "checks / Build" ;;
    lumora-ai-appkit) echo "Format, typecheck, build, secrets" ;;
    lumora-ai-platform) echo "Format, build, test, secrets" ;;
    *) echo "$LIBRARY" ;;
  esac
}
PRODUCTS="lumora-ads lumora-ads-web lumora-landing"
STAGING_DEPLOY="deploy / Build, test, deploy and smoke test"

ruleset() { # repo branch checks(|-separated) merge-methods(json) bypass(json)
  jq -n --arg name "lumora-$2" --arg ref "refs/heads/$2" --arg checks "$3" --argjson methods "$4" --argjson bypass "$5" '{
    name: $name, target: "branch", enforcement: "active", bypass_actors: $bypass,
    conditions: { ref_name: { include: [$ref], exclude: [] } },
    rules: [
      { type: "deletion" },
      { type: "non_fast_forward" },
      { type: "pull_request", parameters: {
          required_approving_review_count: 0, dismiss_stale_reviews_on_push: false, require_code_owner_review: false,
          require_last_push_approval: false, required_review_thread_resolution: true, allowed_merge_methods: $methods } },
      { type: "required_status_checks", parameters: {
          strict_required_status_checks_policy: false, do_not_enforce_on_create: false,
          required_status_checks: ($checks | split("|") | map({ context: . })) } }
    ] }'
}

for repo in $REPOS; do
  branches=$(gh api "repos/$OWNER/$repo/branches?per_page=100" --jq '[.[].name | select(. == "develop" or . == "staging" or . == "main")] | join(" ")')
  for branch in $branches; do
    checks="$(checks_for "$repo")|Branch flow"
    methods='["merge","squash"]'; bypass='[]'
    if [ "$branch" != develop ]; then
      # Promotions and merge-backs keep both histories: merge commits only.
      methods='["merge"]'
      bypass="[{\"actor_id\":$ACTIONS_APP,\"actor_type\":\"Integration\",\"bypass_mode\":\"always\"}]"
    fi
    if [ "$branch" = main ] && [[ " $PRODUCTS " == *" $repo "* ]]; then checks="$checks|$STAGING_DEPLOY"; fi
    body=$(ruleset "$repo" "$branch" "$checks" "$methods" "$bypass")
    if [ "$DRY_RUN" = --export ]; then
      mkdir -p "$(dirname "$0")/rulesets/$repo"; echo "$body" | jq . > "$(dirname "$0")/rulesets/$repo/lumora-$branch.json"; continue
    fi
    if [ "$DRY_RUN" = --dry-run ]; then echo "== $repo $branch"; echo "$body" | jq -c '{name, bypass_actors, checks: [.rules[3].parameters.required_status_checks[].context], methods: .rules[2].parameters.allowed_merge_methods}'; continue; fi
    id=$(gh api "repos/$OWNER/$repo/rulesets" --jq ".[] | select(.name == \"lumora-$branch\") | .id" 2>/dev/null || true)
    if [ -n "$id" ]; then
      echo "$body" | gh api -X PUT "repos/$OWNER/$repo/rulesets/$id" --input - --jq '"\(.name) updated"' | sed "s#^#$repo: #"
    else
      if ! out=$(echo "$body" | gh api -X POST "repos/$OWNER/$repo/rulesets" --input - --jq '"\(.name) created"' 2>&1); then
        echo "$repo: lumora-$branch NOT created: $out"
        continue
      fi
      echo "$repo: $out"
    fi
  done
done
