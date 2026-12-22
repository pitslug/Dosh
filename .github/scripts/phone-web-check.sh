#!/usr/bin/env bash
# Checks the phone version's web export (docs/SPEC.md 4.44) before it can reach an image:
# - the page is there and runs no inline script (the server's policy allows none, so one would fail silently);
# - every file under _expo/ and assets/ is named by its content, because the server caches them for a year;
# - none of the website's fixture data reached the bundle (src/web/scripts/check-no-fixtures.mjs, as for the website).
# Usage: phone-web-check.sh <export folder>
set -euo pipefail

dir="${1:?Usage: phone-web-check.sh <export folder>}"
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
fail=0

page="$dir/index.html"
if [ ! -f "$page" ]; then
  echo "::error::$page is missing: the export made no page."
  exit 1
fi

# A <script> tag with no src attribute holds inline code.
if grep -oiE '<script[^>]*>' "$page" | grep -viE '\bsrc=' | grep -q .; then
  echo "::error::$page has an inline <script>. The server's policy runs scripts only from files."
  fail=1
fi

# Content-named: the file's name holds a run of at least 16 hex digits (Expo uses an MD5 for assets, a longer hash for scripts).
for sub in _expo assets; do
  [ -d "$dir/$sub" ] || continue
  while IFS= read -r -d '' file; do
    name="$(basename "$file")"
    if ! printf '%s' "$name" | grep -qiE '[0-9a-f]{16,}'; then
      echo "::error::$file is not named by its content, but files under /phone/$sub/ are cached for a year."
      fail=1
    fi
  done < <(find "$dir/$sub" -type f -print0)
done

node "$here/../../src/web/scripts/check-no-fixtures.mjs" "$dir" || fail=1

exit "$fail"
