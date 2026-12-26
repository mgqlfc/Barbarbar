#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"

output="${1:-build}"
app="$output/Barbarbar.app"
platform="$(uname -m)"
if [[ "${LUMIBAR_UNIVERSAL:-0}" == 1 ]]; then platform=Universal; fi
image="${2:-$output/Barbarbar-macOS-$platform.dmg}"
if [[ ! -d "$app" ]]; then
  bash build.sh "$output"
fi
codesign --verify --strict --all-architectures "$app"
if [[ "$platform" == Universal ]]; then
  test "$(plutil -extract LSMinimumSystemVersion raw "$app/Contents/Info.plist")" = 26.0
  media="$app/Contents/Resources/media-control"
  bash verify-universal.sh "$app/Contents/MacOS/LumiBar" \
    "$media/Frameworks/MediaRemoteAdapter.framework/MediaRemoteAdapter" \
    "$media/lib/media-control/MediaRemoteAdapterTestClient"
fi
stage="$(mktemp -d "$output/package.XXXXXX")"
trap 'rm -rf "$stage"' EXIT
ditto "$app" "$stage/Barbarbar.app"
ln -s /Applications "$stage/Applications"
hdiutil create -fs HFS+ -volname Barbarbar -srcfolder "$stage" -format UDZO -ov "$image"
