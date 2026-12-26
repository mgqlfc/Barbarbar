#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"

output="${1:-build}"
app="$output/Barbarbar.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
sdk="$(xcrun --sdk macosx --show-sdk-path)"
IFS=. read -r sdk_major sdk_minor _ <<< "$(xcrun --sdk macosx --show-sdk-version)"
minimum="$(plutil -extract LSMinimumSystemVersion raw Resources/Info.plist)"
archs=("$(uname -m)")
if [[ "${LUMIBAR_UNIVERSAL:-0}" == 1 ]]; then
  minimum=26.0
  archs=(arm64 x86_64)
  media="${LUMIBAR_MEDIA_CONTROL_ROOT:?Universal builds require a dual-architecture media-control directory}"
  test -x "$media/bin/media-control" && test -f "$media/lib/media-control/mediaremote-adapter.pl" || {
    echo "Incomplete media-control installation" >&2
    exit 1
  }
  bash verify-universal.sh "$media/Frameworks/MediaRemoteAdapter.framework/MediaRemoteAdapter" \
    "$media/lib/media-control/MediaRemoteAdapterTestClient"
fi
identity="${LUMIBAR_SIGN_IDENTITY:--}"
local_identity="$HOME/Library/Application Support/LumiBar/Signing/identity"
signing_options=()
if [[ -z "${LUMIBAR_SIGN_IDENTITY+x}" && -f "$local_identity" ]]; then
  identity="$(<"$local_identity")"
  if [[ ! "$identity" =~ ^[[:xdigit:]]{40}$ ]]; then
    printf 'Invalid LumiBar local signing certificate fingerprint: %s\n' "$local_identity" >&2
    exit 1
  fi
  signing_options=(--keychain "$HOME/Library/Keychains/login.keychain-db" --timestamp=none)
fi
compiler=(xcrun --sdk macosx swiftc -O -swift-version 6 -parse-as-library
  -sdk "$sdk" -module-cache-path "$output/ModuleCache")
swift_options=()
# The old activity extension was a macOS 27-only feature.
if [[ "$minimum" == 27.* && ( "$sdk_major" -gt 27 || ( "$sdk_major" -eq 27 && "${sdk_minor:-0}" -ge 3 ) ) ]]; then
  swift_options+=(-D LUMIBAR_LEGACY_ACTIVITY_CLEANUP)
fi

cp Resources/Info.plist "$app/Contents/Info.plist"
plutil -replace LSMinimumSystemVersion -string "$minimum" "$app/Contents/Info.plist"
rm -rf "$app/Contents/PlugIns/LumiBarLiveActivity.appex" "$app/Contents/Resources/Metadata.appintents"
qq_des="Vendor/QQMusicDES"
slices=()
for arch in "${archs[@]}"; do
  slice="$output/$arch"
  mkdir -p "$slice"
  clang=(xcrun --sdk macosx clang -arch "$arch" -mmacosx-version-min="$minimum" -O2 -fvisibility=hidden)
  "${clang[@]}" -c "$qq_des/des.c" -o "$slice/qq-des.o"
  "${clang[@]}" -c "$qq_des/QQMusicDES.c" -o "$slice/qq-qrc.o"
  "${compiler[@]}" -target "$arch-apple-macosx$minimum" -module-name LumiBar -whole-module-optimization \
    ${swift_options[@]+"${swift_options[@]}"} -I "$qq_des" -I Shared/LocalKeychain \
    Sources/*.swift "$slice/qq-des.o" "$slice/qq-qrc.o" -o "$slice/LumiBar"
  slices+=("$slice/LumiBar")
done
if (( ${#slices[@]} == 1 )); then
  cp "${slices[0]}" "$app/Contents/MacOS/LumiBar"
else
  xcrun lipo -create "${slices[@]}" -output "$app/Contents/MacOS/LumiBar"
  bash verify-universal.sh "$app/Contents/MacOS/LumiBar"
fi
cp "$qq_des/LICENSE.txt" "$app/Contents/Resources/QQMusicDES-LICENSE.txt"
assets="../LumiBar/Assets"
if [[ -f "$assets/weather-icons-clean.png" ]]; then
  cp "$assets/weather-icons-clean.png" "$app/Contents/Resources/"
fi
if [[ -d "$assets/Weather" ]]; then
  mkdir -p "$app/Contents/Resources/Weather"
  cp "$assets/Weather/"*.png "$assets/Weather/LICENSE.txt" "$app/Contents/Resources/Weather/"
fi
# Keep the matching static ICNS for Command Line Tools builds. Use full Xcode only for Icon Composer.
icon_developer="${DEVELOPER_DIR:-$(xcode-select -p)}"
for developer in "$icon_developer" /Applications/Xcode{,-beta}.app/Contents/Developer; do
  if [[ -x "$developer/usr/bin/actool" ]]; then
    icon_developer="$developer"
    break
  fi
done
if [[ -x "$icon_developer/usr/bin/actool" ]]; then
  DEVELOPER_DIR="$icon_developer" xcrun actool Resources/Barbarbar.icon \
    --platform macosx --minimum-deployment-target "$minimum" --app-icon Barbarbar \
    --output-partial-info-plist "$output/icon.plist" --output-format human-readable-text \
    --compile "$app/Contents/Resources" >&2
  plutil -insert CFBundleIconName -string Barbarbar "$app/Contents/Info.plist"
  mv -f "$app/Contents/Resources/Barbarbar.icns" "$app/Contents/Resources/LumiBar.icns"
else
  rm -f "$app/Contents/Resources/Assets.car"
  cp Resources/LumiBar.icns "$app/Contents/Resources/LumiBar.icns"
fi
cp Resources/BarbarbarTray.png "$app/Contents/Resources/"
cp Resources/WeatherMoonTexture.png Resources/WeatherMoonTexture-NOTICE.txt "$app/Contents/Resources/"
if [[ -f "$assets/Fonts/Geist-VariableFont_wght.ttf" ]]; then
  cp "$assets/Fonts/Geist-VariableFont_wght.ttf" "$assets/Fonts/Geist-OFL.txt" "$app/Contents/Resources/"
fi
reference="../../outputs/Mac前端还原包"
if [[ -f "$reference/fixtures.json" && -f "$reference/fixtures/reference-cover.png" ]]; then
  mkdir -p "$app/Contents/Resources/Reference"
  cp "$reference/fixtures.json" "$reference/fixtures/reference-cover.png" "$app/Contents/Resources/Reference/"
fi
for media_root in "${LUMIBAR_MEDIA_CONTROL_ROOT:-}" /opt/homebrew/opt/media-control /usr/local/opt/media-control \
    /Applications/Lyrimuse.app/Contents/Resources/media-control; do
  [[ -n "$media_root" && -x "$media_root/bin/media-control" && -d "$media_root/Frameworks" ]] || continue
  media_target="$app/Contents/Resources/media-control"
  for directory in bin lib Frameworks; do
    ditto "$media_root/$directory" "$media_target/$directory"
  done
  cp Resources/media-control-LICENSE.txt "$media_target/LICENSE"
  if (( ${#archs[@]} > 1 )); then
    codesign --force --sign - "$media_target/Frameworks/MediaRemoteAdapter.framework"
    codesign --force --sign - "$media_target/lib/media-control/MediaRemoteAdapterTestClient"
  fi
  break
done
codesign --force --sign "$identity" ${signing_options[@]+"${signing_options[@]}"} "$app"
printf '%s\n' "$app"
