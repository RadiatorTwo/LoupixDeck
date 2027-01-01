#!/usr/bin/env bash
# Wraps a published macOS build of LoupixDeck into LoupixDeck.app and packs that into a disk image.
#
#   build-dmg.sh <publish-dir> <osx-arm64|osx-x64> <version> <output.dmg>
#
# The app is signed ad hoc: no Apple Developer ID and no notarisation. Apple Silicon refuses to run
# code that carries no signature at all, so the ad hoc signature is the least that starts there.
# Gatekeeper still blocks the first start of a downloaded copy until the user allows it.
#
# Runs on macOS only (codesign, lipo, hdiutil).
set -euo pipefail

if [ "$#" -ne 4 ]; then
  echo "usage: $0 <publish-dir> <osx-arm64|osx-x64> <version> <output.dmg>" >&2
  exit 2
fi

publish_dir=$1
rid=$2
version=$3
dmg=$4

case "$rid" in
  osx-arm64) arch=arm64 ;;
  osx-x64) arch=x86_64 ;;
  *)
    echo "Unknown runtime identifier '$rid'" >&2
    exit 2
    ;;
esac

if [ ! -f "$publish_dir/LoupixDeck" ]; then
  echo "No LoupixDeck executable in '$publish_dir'" >&2
  exit 1
fi

here="$(cd "$(dirname "$0")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

stage="$work/stage"
app="$stage/LoupixDeck.app"
macos_dir="$app/Contents/MacOS"
mkdir -p "$macos_dir" "$app/Contents/Resources"

# The whole publish folder sits next to the executable, as the .NET host expects it.
cp -R "$publish_dir"/. "$macos_dir/"
find "$macos_dir" -name '*.pdb' -delete
chmod +x "$macos_dir/LoupixDeck"

sed "s/__VERSION__/$version/g" "$here/Info.plist" > "$app/Contents/Info.plist"
cp "$here/LoupixDeck.icns" "$app/Contents/Resources/LoupixDeck.icns"

# A binary of the other architecture would sit in the bundle unnoticed and fail at start. The
# libraries from NuGet are universal, so the wanted architecture only has to be among theirs.
checked=0
while IFS= read -r -d '' binary; do
  archs="$(lipo -archs "$binary")"
  case " $archs " in
    *" $arch "*) ;;
    *)
      echo "::error::$binary is built for '$archs', expected $arch" >&2
      exit 1
      ;;
  esac
  checked=$((checked + 1))
done < <(find "$macos_dir" -type f \( -name '*.dylib' -o -name LoupixDeck -o -name createdump \) -print0)
echo "Checked $checked binaries: all $arch."

# Every file in Contents/MacOS counts as code and needs its own signature before the bundle is
# sealed. Extended attributes left on a file would make codesign refuse it.
xattr -cr "$app"
find "$macos_dir" -type f -print0 | xargs -0 -n 1 codesign --force --sign - --timestamp=none
codesign --force --sign - --timestamp=none "$app"
codesign --verify --deep --strict "$app"

ln -s /Applications "$stage/Applications"
sed "s/__VERSION__/$version/g" "$here/READ-ME.txt" > "$stage/READ-ME.txt"

# hdiutil now and then fails with "Resource busy" on a hosted runner, so it gets a few tries.
volume="LoupixDeck $version (macOS beta, unsigned)"
attempt=1
until hdiutil create -volname "$volume" -srcfolder "$stage" -fs HFS+ -format UDZO -ov "$dmg"; do
  if [ "$attempt" -ge 5 ]; then
    echo "hdiutil create failed $attempt times" >&2
    exit 1
  fi
  attempt=$((attempt + 1))
  sleep 5
done

# The signatures of the managed assemblies live in extended attributes. Check the copy inside the
# image, so an image that lost them does not ship.
mount_point="$work/mount"
mkdir -p "$mount_point"
hdiutil attach "$dmg" -nobrowse -readonly -mountpoint "$mount_point"
sealed=0
if codesign --verify --deep --strict "$mount_point/LoupixDeck.app"; then
  sealed=1
fi
hdiutil detach "$mount_point" || hdiutil detach "$mount_point" -force
if [ "$sealed" -ne 1 ]; then
  echo "::error::The app inside $dmg does not pass its signature check" >&2
  exit 1
fi

echo "Built $dmg ($volume)"
