#!/usr/bin/env bash
# Whether a release (or a Windows test build) can be completed, asked before anything is published (docs/SPEC.md 4.16,
# 4.35). Run by CI's image job on a release tag, before the image is pushed, and by windows-release.yml for every release
# and test build, so a test build runs it first.
#
#   release-ready.sh <tag> <release notes file>      with GH_TOKEN and GH_REPO set
#
# Refuses (exit 1) when the notes file is missing, when a GitHub Release (a draft included) of that tag exists, or when
# GitHub's answer is anything but "release not found". With ANDROID_KEYSTORE_SET set to `false` (the image job), it also
# refuses while src/phone/signing-cert.sha256 names a signing key, since the Android release could then never be signed.
# Tested by release-ready.test.sh.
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
