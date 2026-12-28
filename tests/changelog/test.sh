#!/usr/bin/env bash
# Tests for build/changelog.sh. Run: bash tests/changelog/test.sh
set -uo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$here/../.." && pwd)"
cl="${CHANGELOG_SH:-$root/build/changelog.sh}"
fx="$here/fixtures/CHANGELOG.md"
failures=0

check() { # check <name> <expected rc> <expected stdout> <actual rc> <actual stdout>
  if [[ "$4" == "$2" && "$5" == "$3" ]]; then
    echo "PASS: $1"
  else
    echo "FAIL: $1 (rc $4, expected $2)"
    diff <(printf '%s\n' "$3") <(printf '%s\n' "$5") | sed 's/^/    /'
    failures=$((failures + 1))
  fi
}

run() { out="$(bash "$cl" "$@" 2>/dev/null)"; rc=$?; }

run section 2.2.0 "$fx"
check "section found (body only, nested + sub-sections)" 0 "* Released feature
    * nested detail

Fixes

* A fix" "$rc" "$out"

run section 2.1.10 "$fx"
check "section without underline" 0 "* Not underlined" "$rc" "$out"

run section 2.1.1 "$fx"
check "section missing exits 3 (no prefix match)" 3 "" "$rc" "$out"

run section 1.0.0 "$fx"
check "last section in file" 0 "* Last section line" "$rc" "$out"

run check-released 3.0.0 "$fx"
check "check-released rejects (unreleased) heading" 4 "" "$rc" "$out"

run check-released 2.2.0 "$fx"
check "check-released accepts released heading" 0 "" "$rc" "$out"

run check-released 9.9.9 "$fx"
check "check-released missing exits 3" 3 "" "$rc" "$out"

run unreleased "$fx"
check "unreleased prints first (unreleased) body" 0 "* Next thing" "$rc" "$out"

printf 'Change Log\n\nVersion 1.0.0\n* x\n' > "${TMPDIR:-/tmp}/cl-none.$$"
run unreleased "${TMPDIR:-/tmp}/cl-none.$$"
rm -f "${TMPDIR:-/tmp}/cl-none.$$"
check "unreleased missing exits 3" 3 "" "$rc" "$out"

# The repo CHANGELOG.md: 2.1.0 is released and its section has a body.
run check-released 2.1.0 "$root/CHANGELOG.md"
released_rc=$rc
run section 2.1.0 "$root/CHANGELOG.md"
if [[ $released_rc -eq 0 && $rc -eq 0 && -n "$out" && "$(head -n1 <<<"$out")" != Version* && "$(grep -c "^Version " <<<"$out")" -eq 0 ]]; then
  echo "PASS: repo CHANGELOG.md has a released 2.1.0 section with a body"
else
  echo "FAIL: repo CHANGELOG.md released 2.1.0 section (check-released rc $released_rc, section rc $rc)"
  failures=$((failures + 1))
fi

if [[ $failures -gt 0 ]]; then
  echo "$failures test(s) failed"
  exit 1
fi
echo "all tests passed"
