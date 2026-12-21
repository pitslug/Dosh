#!/usr/bin/env bash
# Tests for delete-test-builds.sh, run in CI's Web client job. A fake gh on PATH answers the listings and records every
# delete, so nothing here reaches GitHub.
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
script="$here/delete-test-builds.sh"
failures=0
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# The fake: `gh release list` prints $work/releases, `gh api --paginate .../matching-refs/tags/` prints $work/refs, and
# every other call is appended to $work/calls. A call whose text is listed in $work/refuse fails.
mkdir -p "$work/bin"
cat > "$work/bin/gh" <<'FAKE'
#!/usr/bin/env bash
dir="$FAKE_GH_DIR"
case "$*" in
  "release list"*) [ -f "$dir/list-fails" ] && exit 1; cat "$dir/releases"; exit 0 ;;
  "api --paginate"*matching-refs*) [ -f "$dir/refs-fail" ] && exit 1; cat "$dir/refs"; exit 0 ;;
esac
echo "$*" >> "$dir/calls"
if [ -f "$dir/refuse" ] && grep -qxF "$*" "$dir/refuse"; then exit 1; fi
exit 0
FAKE
chmod +x "$work/bin/gh"

run() { # run <keep>: runs the script against the fake; sets $rc and $calls
  : > "$work/calls"
  FAKE_GH_DIR="$work" GH_REPO=owner/repo PATH="$work/bin:$PATH" bash "$script" "$@" > "$work/out" 2>&1; rc=$?
  calls="$(cat "$work/calls")"
}

check() { # check <description> <condition result 0|1>
  if [ "$2" -eq 0 ]; then echo "ok: $1"; else echo "FAIL: $1"; cat "$work/out"; echo "calls:"; echo "$calls"; failures=$((failures + 1)); fi
}

printf '%s\n' 'v1.3.1 false' '1.3.2-test.40 false' '1.3.2-test.41 true' 'test-1.0.1-test.3 false' '1.3.2-test.42 false' 'v1.3.0 false' > "$work/releases"
printf '%s\n' 'refs/tags/v1.3.1' 'refs/tags/1.3.2-test.40' 'refs/tags/1.3.2-test.42' 'refs/tags/1.3.2-test.7' 'refs/tags/test-0.9.1-test.2' 'refs/tags/1.3.2-test.7x' > "$work/refs"
rm -f "$work/refuse" "$work/list-fails"

run
check 'with nothing kept every test build release goes, with its tag' "$( [ $rc -eq 0 ] \
  && grep -qxF 'release delete 1.3.2-test.40 --cleanup-tag --yes' <<< "$calls" \
  && grep -qxF 'release delete 1.3.2-test.42 --cleanup-tag --yes' <<< "$calls" \
  && grep -qxF 'release delete test-1.0.1-test.3 --cleanup-tag --yes' <<< "$calls"; echo $?)"
check 'a draft has no tag, so it is deleted without one' "$(grep -qxF 'release delete 1.3.2-test.41 --yes' <<< "$calls"; echo $?)"
check 'tags left without a release go, in both shapes' "$( grep -qxF 'api -X DELETE repos/owner/repo/git/refs/tags/1.3.2-test.7' <<< "$calls" \
  && grep -qxF 'api -X DELETE repos/owner/repo/git/refs/tags/test-0.9.1-test.2' <<< "$calls"; echo $?)"
check 'a release and its tag are never touched' "$(! grep -q 'v1\.3\.' <<< "$calls"; echo $?)"
check 'a tag of another shape is never touched' "$(! grep -q 'test\.7x' <<< "$calls"; echo $?)"

run 1.3.2-test.42
check 'the build named is kept, release and tag' "$( [ $rc -eq 0 ] && ! grep -q '1\.3\.2-test\.42' <<< "$calls" \
  && grep -qxF 'release delete 1.3.2-test.40 --cleanup-tag --yes' <<< "$calls"; echo $?)"

echo 'release delete 1.3.2-test.40 --cleanup-tag --yes' > "$work/refuse"
run
check 'a delete that fails fails the run, after every other delete was tried' "$( [ $rc -ne 0 ] \
  && grep -qxF 'release delete 1.3.2-test.42 --cleanup-tag --yes' <<< "$calls" \
  && grep -qxF 'api -X DELETE repos/owner/repo/git/refs/tags/1.3.2-test.7' <<< "$calls"; echo $?)"
check 'the tag of a release that could not be deleted stays, so no release loses its tag' "$(! grep -qxF 'api -X DELETE repos/owner/repo/git/refs/tags/1.3.2-test.40' <<< "$calls"; echo $?)"
rm -f "$work/refuse"

touch "$work/list-fails"
run
check 'releases that cannot be listed fail the run and delete nothing, since no tag can be told from a release'\''s' \
  "$( [ $rc -ne 0 ] && [ -z "$calls" ]; echo $?)"
rm -f "$work/list-fails"

touch "$work/refs-fail"
run
check 'tags that cannot be listed fail the run, after the releases were deleted' "$( [ $rc -ne 0 ] \
  && grep -qxF 'release delete 1.3.2-test.42 --cleanup-tag --yes' <<< "$calls" && ! grep -q '^api -X DELETE' <<< "$calls" \
  && grep -qF 'Could not list the tags' "$work/out"; echo $?)"
rm -f "$work/refs-fail"

if [ "$failures" -ne 0 ]; then echo "$failures failed."; exit 1; fi
echo 'All passed.'
