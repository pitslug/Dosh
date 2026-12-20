#!/usr/bin/env bash
# Signs the Android app's APK with the owner's key (docs/SPEC.md 4.41). It runs in a job of its own that builds nothing and installs
# no package, because it is the only place that holds the key:
#
#   bash .github/scripts/phone-sign.sh <unsigned.apk> <signed.apk>
#
# with ANDROID_KEYSTORE_BASE64 and ANDROID_KEYSTORE_PASSWORD set. The certificate the APK ends up with must be the one named in
# src/phone/signing-cert.sha256: a phone refuses an update signed by any other, so the wrong key must never be published.
set -euo pipefail
unsigned="$1"; signed="$2"
expected="$(tr -d '[:space:]:' < "$(dirname "$0")/../../src/phone/signing-cert.sha256" | tr 'A-F' 'a-f')"
[[ "$expected" =~ ^[0-9a-f]{64}$ ]] || { echo "::error::src/phone/signing-cert.sha256 does not hold a certificate's SHA-256."; exit 1; }
[[ -n "${ANDROID_KEYSTORE_BASE64:-}" && -n "${ANDROID_KEYSTORE_PASSWORD:-}" ]] || { echo "::error::The signing key's secrets are not set in GitHub (docs/DEPLOY.md "Signing the Android app")."; exit 1; }
tools="$(ls -d "$ANDROID_HOME"/build-tools/* | sort -V | tail -1)"
signer() { if [[ -f "$tools/apksigner" ]]; then "$tools/apksigner" "$@"; else java -jar "$tools/lib/apksigner.jar" "$@"; fi; }
export ANDROID_KEYSTORE_PASSWORD="${ANDROID_KEYSTORE_PASSWORD%%[$'\r\n']*}" # a line end a console added is not part of it
umask 077
key="$(mktemp)"; trap 'rm -f "$key"' EXIT
printf '%s' "$ANDROID_KEYSTORE_BASE64" | base64 --decode > "$key"
signer sign --ks "$key" --ks-type PKCS12 --ks-pass env:ANDROID_KEYSTORE_PASSWORD --out "$signed" "$unsigned"
rm -f "$key"
actual="$(signer verify --print-certs "$signed" | sed -nE 's/^.*certificate SHA-256 digest: ([0-9a-f]{64}).*$/\1/p' | sort -u)"
if [[ "$actual" != "$expected" ]]; then
  rm -f "$signed"
  echo "::error::The APK was signed by another key than src/phone/signing-cert.sha256 names: $actual"; exit 1
fi
echo "Signed by the owner's key: $actual"
