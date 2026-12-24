#!/usr/bin/env bash
# Tests for release-ready.sh, run in CI's Web client job. A fake gh on PATH gives the answer in $work/answer (exit code
# in $work/code) about the release and the one in $work/tag-answer and $work/tag-code about the tag, so nothing here
# reaches GitHub. Runs in a folder of its own, which stands for the repository root.
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
script="$here/release-ready.sh"
failures=0
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

mkdir -p "$work/bin" "$work/repo/docs/release-notes" "$work/repo/src/phone"
cat > "$work/bin/gh" <<'FAKE'
#!/usr/bin/env bash
echo "$*" >> "$FAKE_GH_DIR/calls"
kind=; [ "$1" != "api" ] || kind=tag-
cat "$FAKE_GH_DIR/${kind}answer"
exit "$(cat "$FAKE_GH_DIR/${kind}code")"
FAKE
chmod +x "$work/bin/gh"

answer() { printf '%s\n' "$2" > "$work/answer"; echo "$1" > "$work/code"; }
tag_answer() { printf '%s\n' "$2" > "$work/tag-answer"; echo "$1" > "$work/tag-code"; }
run() { # run [env...] -- <args>: sets $rc and $out
  : > "$work/calls"
  out=$(cd "$work/repo" && env FAKE_GH_DIR="$work" GH_REPO=owner/repo GITHUB_REF=refs/heads/main PATH="$work/bin:$PATH" "$@" 2>&1); rc=$?
}
expect() { # expect <description> <wanted exit 0|1> <text the output must hold>
  if { [ "$2" -eq 0 ] && [ "$rc" -eq 0 ]; } || { [ "$2" -ne 0 ] && [ "$rc" -ne 0 ]; }; then
    if grep -qF -- "$3" <<< "$out"; then echo "ok: $1"; return; fi
  fi
  echo "FAIL: $1 (exit $rc)"; echo "$out"; failures=$((failures + 1))
}

echo 'Notes.' > "$work/repo/docs/release-notes/v1.3.1.md"

tag_answer 1 '{"message":"Not Found"} gh: Not Found (HTTP 404)'
answer 1 'release not found'
run bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
expect 'notes there and no release: ready' 0 'no release v1.3.1 yet'
grep -qxF 'release view v1.3.1 --json tagName' "$work/calls" && echo 'ok: it asks GitHub for that tag' \
  || { echo 'FAIL: it did not ask GitHub for that tag'; failures=$((failures + 1)); }

run bash "$script" v1.3.2 docs/release-notes/v1.3.2.md
expect 'a missing notes file is refused' 1 'release notes file docs/release-notes/v1.3.2.md is missing'

answer 0 '{"tagName":"v1.3.1"}'
run bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
expect 'an existing release (a draft included) is refused' 1 'The release v1.3.1 already exists.'

for other in 'HTTP 401: Bad credentials' 'error connecting to api.github.com' ''; do
  answer 1 "$other"
  run bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
  expect "any other answer is refused, never taken as absent: '$other'" 1 'Could not check whether the release v1.3.1 exists.'
done

answer 1 'release not found'
touch "$work/repo/src/phone/signing-cert.sha256"
run env ANDROID_KEYSTORE_SET=false bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
expect 'a signing key named with no keystore secret is refused' 1 'no ANDROID_KEYSTORE_BASE64 secret'
run env ANDROID_KEYSTORE_SET=true bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
expect 'a signing key named with its secret set is ready' 0 'no release v1.3.1 yet'
run bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
expect 'without ANDROID_KEYSTORE_SET (the Windows job) the key is not asked about' 0 'no release v1.3.1 yet'
rm "$work/repo/src/phone/signing-cert.sha256"
run env ANDROID_KEYSTORE_SET=false bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
expect 'no signing key named: no secret needed' 0 'no release v1.3.1 yet'

# The Android app: ANDROID_APK is set (empty when there is none) only by windows-release.yml.
touch "$work/repo/src/phone/signing-cert.sha256"
run env ANDROID_APK= bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
expect 'a signing key named with no signed app is refused' 1 'the Android build gave no signed app'
run env ANDROID_APK=android-apk bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
expect 'a signing key named with a signed app is ready' 0 'does not exist yet'
rm "$work/repo/src/phone/signing-cert.sha256"
run env ANDROID_APK= bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
expect 'no signing key named: no signed app needed' 0 'does not exist yet'

# The tag.
run bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
grep -qxF 'api repos/owner/repo/git/ref/tags/v1.3.1' "$work/calls" && echo 'ok: it asks GitHub for the tag itself' \
  || { echo 'FAIL: it did not ask GitHub for the tag itself'; failures=$((failures + 1)); }
tag_answer 0 '{"ref":"refs/tags/v1.3.1"}'
run bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
expect 'a tag that exists is refused' 1 'The tag v1.3.1 already exists.'
run env GITHUB_REF=refs/tags/v1.3.1 bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
expect "the tag this run was pushed for is not refused" 0 "The tag v1.3.1 is this run's own."
run env GITHUB_REF=refs/tags/v1.3.10 bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
expect "another tag's run does not excuse it" 1 'The tag v1.3.1 already exists.'
for other in 'HTTP 401: Bad credentials' 'error connecting to api.github.com' ''; do
  tag_answer 1 "$other"
  run bash "$script" v1.3.1 docs/release-notes/v1.3.1.md
  expect "any other answer about the tag is refused, never taken as absent: '$other'" 1 'Could not check whether the tag v1.3.1 exists.'
done

if [ "$failures" -ne 0 ]; then echo "$failures failed."; exit 1; fi
echo 'All passed.'
