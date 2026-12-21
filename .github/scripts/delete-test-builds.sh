#!/usr/bin/env bash
# Deletes every Windows test build's release and tag (docs/SPEC.md 4.35), except the one named. Used by CI's release (keeps
# none, once a release is out) and by the test build workflow (keeps the build it has just published).
#
#   delete-test-builds.sh [<test build to keep>]      with GH_TOKEN and GH_REPO set
#
# Both tag shapes are test builds: X.Y.Z-test.<n>, and test-X.Y.Z-test.<n> from before 18 December 2026. A draft has no
# tag, so it is deleted without one. Then tags left without a release are deleted; the tag of any release still listed
# is never touched, so a release whose delete failed keeps its tag. Everything is tried; the script exits 1 if anything
# could not be listed or deleted, and the caller decides whether that fails its job. Tested by delete-test-builds.test.sh.
set -uo pipefail

keep="${1:-}"
shape='^(test-)?[0-9]+\.[0-9]+\.[0-9]+-test\.[0-9]+$'
failed=0

if ! releases=$(gh release list --limit 1000 --json tagName,isDraft --jq '.[] | "\(.tagName) \(.isDraft)"'); then
  # Without the list no tag can be told from a release's, so nothing is deleted.
  echo "::error::Could not list the releases; no test build was deleted."
  exit 1
fi

listed=' '
while read -r tag draft; do
  [ -n "$tag" ] || continue
  listed+="$tag "
  [[ "$tag" =~ $shape ]] || continue
  [ "$tag" != "$keep" ] || continue
  echo "Deleting the test build $tag"
  if [ "$draft" = "true" ]; then
    gh release delete "$tag" --yes || { echo "::warning::Could not delete the release $tag."; failed=1; }
  else
    gh release delete "$tag" --cleanup-tag --yes || { echo "::warning::Could not delete the release $tag."; failed=1; }
  fi
done <<< "$releases"

if refs=$(gh api --paginate "repos/$GH_REPO/git/matching-refs/tags/" --jq '.[].ref'); then
  while read -r ref; do
    tag="${ref#refs/tags/}"
    [ -n "$tag" ] || continue
    [[ "$tag" =~ $shape ]] || continue
    [ "$tag" != "$keep" ] || continue
    # A listed release's tag went with it, or stays with a release that could not be deleted.
    [[ "$listed" != *" $tag "* ]] || continue
    echo "Deleting the tag $tag"
    gh api -X DELETE "repos/$GH_REPO/git/$ref" || { echo "::warning::Could not delete the tag $tag."; failed=1; }
  done <<< "$refs"
else
  echo "::warning::Could not list the tags."; failed=1
fi

if [ "$failed" -ne 0 ]; then echo "::error::Some test builds could not be deleted."; exit 1; fi
echo "Every test build but ${keep:-none} is deleted."
