#!/usr/bin/env bash
# Tests for test-filter.sh, run in CI's Web client job.
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
script="$here/test-filter.sh"
failures=0

expect() { # expect <description> <wanted output> <args...>
  local what="$1" want="$2"; shift 2
  local got rc
  got=$(bash "$script" "$@" 2>/dev/null); rc=$?
  if [[ $rc -ne 0 || "$got" != "$want" ]]; then
    echo "FAIL: $what"; echo "  wanted: $want"; echo "  got (exit $rc): $got"; failures=$((failures + 1))
  else
    echo "ok: $what"
  fi
}

refuses() { # refuses <description> <args...>
  local what="$1"; shift
  if bash "$script" "$@" >/dev/null 2>&1; then
    echo "FAIL: $what (was accepted)"; failures=$((failures + 1))
  else
    echo "ok: $what"
  fi
}

lists="A B;C"
expect 'a named share takes its namespaces' \
  'FullyQualifiedName~Budgeting.Api.Tests.A.|FullyQualifiedName~Budgeting.Api.Tests.B.' 1 3 "$lists"
expect 'the second named share takes its own' 'FullyQualifiedName~Budgeting.Api.Tests.C.' 2 3 "$lists"
expect 'the last share takes everything the named ones leave' \
  'FullyQualifiedName!~Budgeting.Api.Tests.A.&FullyQualifiedName!~Budgeting.Api.Tests.B.&FullyQualifiedName!~Budgeting.Api.Tests.C.' 3 3 "$lists"
refuses 'a share past the last is refused' 4 3 "$lists"
refuses 'share 0 is refused' 0 3 "$lists"
refuses 'a total that leaves the last share without a runner is refused' 3 4 "$lists"
refuses 'a total that leaves a named share without a runner is refused' 2 2 "$lists"
refuses 'an empty named share is refused' 2 4 "A;;B"
refuses 'an empty list is refused' 1 2 ""
refuses 'a share that is not a number is refused' x 3 "$lists"

if (( failures > 0 )); then echo "$failures failed"; exit 1; fi
echo "all passed"
