#!/usr/bin/env bash
# Run from the tested dist directory after checking the tag's main ancestry.
set -euo pipefail
repo=$GITHUB_REPOSITORY
zip="FtdMcp-${TAG#v}-win-x64.zip"
assets=("$zip" ftdmcp.exe Install.ps1 LICENSE)
files=()
for asset in "${assets[@]}"; do
  test -s "$asset"
  [[ "$(cat "$asset.sha256")" == "$(sha256sum "$asset")" ]] || {
    echo "Checksum mismatch for $asset." >&2
    exit 1
  }
  files+=("$asset" "$asset.sha256")
done

# GitHub requires Administration: read for this endpoint. Never issue writes with this token.
: "${POLICY_TOKEN:?Set RELEASE_POLICY_READ_TOKEN as described in CONTRIBUTING.md}"
enabled=$(GH_TOKEN="$POLICY_TOKEN" gh api "repos/$repo/immutable-releases" --jq .enabled)
unset POLICY_TOKEN
[[ "$enabled" == true ]] || { echo "Enable immutable releases before publishing." >&2; exit 1; }
commit=$(gh api "repos/$repo/commits/refs/tags/$TAG" --jq .sha)
[[ "$commit" == "$GITHUB_SHA" ]] || { echo "The tag moved." >&2; exit 1; }

# With assets, gh creates a draft, uploads everything, then publishes the draft.
flags=()
if [[ "$TAG" == *-rc* ]]; then flags+=(--prerelease --latest=false); fi
gh release create "$TAG" "${files[@]}" --repo "$repo" --verify-tag \
  --title "FtD MCP ${TAG#v}" --generate-notes "${flags[@]}"

# Allow time for GitHub to issue the signed release attestation.
[[ "$(gh api "repos/$repo/releases/tags/$TAG" --jq .immutable)" == true ]]
for delay in 1 2 4 8 16 32 0; do
  if gh release verify "$TAG" --repo "$repo"; then break; fi
  if (( delay == 0 )); then exit 1; fi
  sleep "$delay"
done
for asset in "${assets[@]}"; do
  gh release verify-asset "$TAG" "$asset" --repo "$repo"
done
