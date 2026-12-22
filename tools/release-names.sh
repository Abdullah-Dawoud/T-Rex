#!/usr/bin/env sh
# Release asset names, in one place.
#
#   tools/release-names.sh check <version> <dist>    fail when an expected file is missing or, once SHA256SUMS.txt exists, is not listed in it
set -eu

mode="${1:?usage: release-names.sh check <version> <dist>}"
version="${2:?version required}"
dist="${3:?dist folder required}"
[ "$mode" = "check" ] || { echo "Unknown mode: $mode" >&2; exit 2; }

RUNTIMES="win-x64 win-arm64 osx-arm64 osx-x64 linux-x64 linux-arm64"

extension() {
  case "$1" in linux-*) echo "tar.gz" ;; *) echo "zip" ;; esac
}

# One archive for every runtime, and the file most people on Windows download.
expected() {
  for rid in $RUNTIMES; do echo "trex-$version-$rid.$(extension "$rid")"; done
  echo "T-Rex-Setup.exe"
}

missing=0
for name in $(expected); do
  if [ ! -f "$dist/$name" ]; then echo "Missing release asset: $name" >&2; missing=1; continue; fi
  if [ -f "$dist/SHA256SUMS.txt" ] && ! awk -v n="$name" '($2 == n || $2 == "*" n) && $1 ~ /^[0-9a-f]+$/ && length($1) == 64 { found = 1 } END { exit !found }' "$dist/SHA256SUMS.txt"; then
    echo "Release asset not listed in SHA256SUMS.txt: $name" >&2; missing=1
  fi
done
[ "$missing" -eq 0 ] || exit 1
echo "All $(expected | wc -l | tr -d ' ') expected release files are present."
