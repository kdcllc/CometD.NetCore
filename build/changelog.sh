#!/usr/bin/env bash
# Reads CHANGELOG.md sections for CI release notes.
#   changelog.sh section <version> [file]         print the body of "Version <version>" (exit 3 if missing)
#   changelog.sh check-released <version> [file]  exit 0 if that heading exists and is not "(unreleased)"
#                                                 (exit 3 if missing, 4 if still unreleased)
#   changelog.sh unreleased [file]                print the body of the first "(unreleased)" section (exit 3 if none)
# A section starts at a line "Version <x> ..." (an optional dashes underline is skipped)
# and ends before the next "Version " line. Trailing blank lines are dropped.
set -euo pipefail

usage() {
  echo "usage: changelog.sh section|check-released <version> [file] | unreleased [file]" >&2
  exit 2
}

# heading <mode> <version> <file>: print the matching heading line (empty if none).
# mode "version" matches "Version <version>"; mode "unreleased" matches the first "(unreleased)" heading.
heading() {
  awk -v mode="$1" -v v="$2" '
    $1 == "Version" && ((mode == "version" && $2 == v) || (mode == "unreleased" && index($0, "(unreleased)"))) { print; exit }
  ' "$3"
}

# body <mode> <version> <file>: print the body of the matching section.
body() {
  awk -v mode="$1" -v v="$2" '
    $1 == "Version" {
      if (inside) { exit }
      if ((mode == "version" && $2 == v) || (mode == "unreleased" && index($0, "(unreleased)"))) {
        inside = 1; first = 1; next
      }
    }
    inside && first && /^-+[[:space:]]*$/ { first = 0; next }
    inside {
      first = 0
      if ($0 ~ /^[[:space:]]*$/) { pending[++p] = $0; next }
      for (j = 1; j <= p; j++) print pending[j]
      p = 0
      print
    }
  ' "$3"
}

cmd="${1:-}"
case "$cmd" in
  section|check-released)
    [[ $# -ge 2 ]] || usage
    version="$2"
    file="${3:-CHANGELOG.md}"
    ;;
  unreleased)
    version=""
    file="${2:-CHANGELOG.md}"
    ;;
  *) usage ;;
esac

[[ -f "$file" ]] || { echo "changelog.sh: file not found: $file" >&2; exit 2; }

case "$cmd" in
  section)
    if [[ -z "$(heading version "$version" "$file")" ]]; then
      echo "changelog.sh: no 'Version $version' section in $file" >&2
      exit 3
    fi
    body version "$version" "$file"
    ;;
  check-released)
    line="$(heading version "$version" "$file")"
    if [[ -z "$line" ]]; then
      echo "changelog.sh: no 'Version $version' section in $file" >&2
      exit 3
    fi
    if [[ "$line" == *"(unreleased)"* ]]; then
      echo "changelog.sh: 'Version $version' is still marked (unreleased) in $file" >&2
      exit 4
    fi
    ;;
  unreleased)
    if [[ -z "$(heading unreleased "" "$file")" ]]; then
      echo "changelog.sh: no (unreleased) section in $file" >&2
      exit 3
    fi
    body unreleased "" "$file"
    ;;
esac
