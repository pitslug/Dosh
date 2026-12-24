#!/usr/bin/env bash
# Whether a release (or a Windows test build) can be completed, asked before anything is published (docs/SPEC.md 4.16,
# 4.35). Run by CI's image job on a release tag, before the image is pushed, and by both jobs of windows-release.yml for
# every release and test build, so a test build runs it first.
#
#   release-ready.sh <tag> <release notes file>      with GH_TOKEN and GH_REPO set
#
# Refuses (exit 1) when the notes file is missing, when a GitHub Release of that tag exists, when the tag exists and is not
# the one this run was pushed for, or when GitHub's answer to either is anything but "not found". GitHub shows a draft only
# to a token that may write, so a draft left behind is refused by windows-release.yml's publishing job, not before.
# While src/phone/signing-cert.sha256 names a signing key it also refuses with ANDROID_KEYSTORE_SET set to `false` (the
# image job), since the Android release could then never be signed, and with ANDROID_APK set but empty (windows-release.yml),
# since a release must never come out without the Android app unnoticed. Tested by release-ready.test.sh.
set -uo pipefail

tag="${1:?the tag}"
notes="${2:?the release notes file}"

if [ ! -f "$notes" ]; then echo "::error::The release notes file $notes is missing."; exit 1; fi

if [ "${ANDROID_KEYSTORE_SET:-}" = "false" ] && [ -f src/phone/signing-cert.sha256 ]; then
  echo "::error::There is an Android signing key (src/phone/signing-cert.sha256), but no ANDROID_KEYSTORE_BASE64 secret to sign with."
  exit 1
fi

if answer=$(gh release view "$tag" --json tagName 2>&1); then
  echo "::error::The release $tag already exists."; exit 1
fi
case "$answer" in
  *'release not found'*) echo "The release notes are there, and there is no release $tag yet." ;;
  *) echo "$answer"; echo "::error::Could not check whether the release $tag exists."; exit 1 ;;
esac

if [ "${ANDROID_APK-unset}" = "" ] && [ -f src/phone/signing-cert.sha256 ]; then
  echo "::error::There is an Android signing key, but the Android build gave no signed app."; exit 1
fi

if [ "${GITHUB_REF:-}" = "refs/tags/$tag" ]; then echo "The tag $tag is this run's own."; exit 0; fi
if answer=$(gh api "repos/$GH_REPO/git/ref/tags/$tag" 2>&1); then
  echo "::error::The tag $tag already exists."; exit 1
fi
case "$answer" in
  *'HTTP 404'*) echo "The tag $tag does not exist yet." ;;
  *) echo "$answer"; echo "::error::Could not check whether the tag $tag exists."; exit 1 ;;
esac
