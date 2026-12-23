#!/bin/bash
# Builds CopyTrail.app (Apple silicon + Intel) and CopyTrail-Mac.dmg into mac/build.
# Needs only Xcode or the Command Line Tools:  mac/build.sh
# The version is the one in Pasteboard.csproj, shared with the Windows app.
set -euo pipefail
cd "$(dirname "$0")"

VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' ../Pasteboard.csproj)
DEST=build
# Assembled in a temporary folder: macOS can add attributes to files in Documents, and codesign refuses them.
OUT=$(mktemp -d)
trap 'rm -rf "$OUT"' EXIT
APP="$OUT/CopyTrail.app"
MIN=13.0
rm -rf "$DEST"
mkdir -p "$DEST" "$APP/Contents/MacOS" "$APP/Contents/Resources"

for ARCH in arm64 x86_64; do
  swiftc -swift-version 5 -parse-as-library -Osize -whole-module-optimization \
    -target "$ARCH-apple-macos$MIN" -module-name CopyTrail \
    Sources/*.swift -o "$OUT/CopyTrail-$ARCH"
done
lipo -create "$OUT/CopyTrail-arm64" "$OUT/CopyTrail-x86_64" -output "$APP/Contents/MacOS/CopyTrail"
strip -x "$APP/Contents/MacOS/CopyTrail"
rm "$OUT/CopyTrail-arm64" "$OUT/CopyTrail-x86_64"

sed "s/@VERSION@/$VERSION/g" Info.plist > "$APP/Contents/Info.plist"

ICONSET="$OUT/AppIcon.iconset"
mkdir "$ICONSET"
for S in 16 32 128 256 512; do
  sips -z $S $S icon.png --out "$ICONSET/icon_${S}x${S}.png" >/dev/null
  sips -z $((S * 2)) $((S * 2)) icon.png --out "$ICONSET/icon_${S}x${S}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/AppIcon.icns"
rm -r "$ICONSET"

# Ad-hoc signature: enough to run, but not notarized by Apple (see README).
codesign --force --sign - "$APP"
codesign --verify --strict "$APP"

STAGE="$OUT/dmg"
mkdir "$STAGE"
cp -R "$APP" "$STAGE/"
ln -s /Applications "$STAGE/Applications"
for TRY in 1 2 3; do   # hdiutil sometimes reports "Resource busy" on CI machines
  hdiutil create -volname CopyTrail -srcfolder "$STAGE" -ov -format UDZO -quiet "$OUT/CopyTrail-Mac.dmg" && break
  [ "$TRY" = 3 ] && exit 1
  sleep 5
done
cp -R "$APP" "$OUT/CopyTrail-Mac.dmg" "$DEST/"
echo "CopyTrail $VERSION"
ls -l "$DEST"
