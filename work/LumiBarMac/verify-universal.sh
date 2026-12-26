#!/bin/bash
set -euo pipefail

# Accept either order and match whole architecture names (arm64e is distinct).
for executable in "$@"; do
  available="$(xcrun lipo -archs "$executable")"
  for arch in arm64 x86_64; do
    if [[ " $available " != *" $arch "* ]]; then
      printf 'Missing architecture %s in %s (found %s)\n' "$arch" "$executable" "$available" >&2
      exit 1
    fi
  done
done
