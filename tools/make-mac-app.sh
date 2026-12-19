#!/usr/bin/env bash
# Builds "SI FileScope.app" for macOS and zips it.
#   tools/make-mac-app.sh <osx-arm64|osx-x64> <macOS ffmpeg> <macOS ffprobe> [out dir]
# FFmpeg and ffprobe must be static macOS builds for that architecture with libvmaf (the CI uses Martin Riedl's
# signed builds). Signing works like StreamScope's: with MAC_SIGN_IDENTITY set (a "Developer ID Application"
# identity in the keychain) everything is signed with the hardened runtime and, with APPLE_ID / APPLE_APP_PASSWORD /
# APPLE_TEAM_ID also set, notarized by Apple and stapled. Otherwise it is ad-hoc signed and macOS asks once.
set -euo pipefail
cd "$(dirname "$0")/.."
RID=$1; FFMPEG=$2; FFPROBE=$3; OUT=${4:-dist}
VER=$(grep -o '<Version>[^<]*' src/FileScope.Mac/FileScope.Mac.csproj | cut -d'>' -f2)
ARCH=$([ "$RID" = osx-arm64 ] && echo "Apple-Silicon" || echo "Intel")
NAME="SI FileScope"
WORK=$(mktemp -d)
dotnet publish src/FileScope.Mac/FileScope.Mac.csproj -c Release -r "$RID" -o "$WORK/pub" >/dev/null
APP="$WORK/$NAME.app"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$WORK/pub/SIFileScope" "$APP/Contents/MacOS/SIFileScope"
find "$WORK/pub" -maxdepth 1 -name "*.dylib" -exec cp {} "$APP/Contents/MacOS/" \;
cp "$FFMPEG" "$APP/Contents/Resources/ffmpeg"
cp "$FFPROBE" "$APP/Contents/Resources/ffprobe"
chmod +x "$APP/Contents/MacOS/SIFileScope" "$APP/Contents/Resources/ffmpeg" "$APP/Contents/Resources/ffprobe"
python3 - "$APP/Contents/Resources/SIFileScope.icns" <<'PY'
import sys
from PIL import Image
im = Image.open('assets/icon-1024.png').convert('RGBA')
im.save(sys.argv[1], sizes=[(16,16),(32,32),(64,64),(128,128),(256,256),(512,512),(1024,1024)])
PY
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>$NAME</string>
  <key>CFBundleDisplayName</key><string>$NAME</string>
  <key>CFBundleIdentifier</key><string>com.streamingidiot.sifilescope</string>
  <key>CFBundleExecutable</key><string>SIFileScope</string>
  <key>CFBundleIconFile</key><string>SIFileScope</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$VER</string>
  <key>CFBundleVersion</key><string>$VER</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.video</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSSupportsAutomaticGraphicsSwitching</key><true/>
  <key>NSAppTransportSecurity</key><dict><key>NSAllowsLocalNetworking</key><true/></dict>
</dict>
</plist>
PLIST
NOTARIZED=0
if [ -n "${MAC_SIGN_IDENTITY:-}" ]; then
  ENT="src/FileScope.Mac/entitlements.plist"
  # inside out: helper binaries and libraries first, then the app
  for f in "$APP/Contents/Resources/ffmpeg" "$APP/Contents/Resources/ffprobe" "$APP"/Contents/MacOS/*.dylib; do
    [ -f "$f" ] && codesign --force --timestamp --options runtime -s "$MAC_SIGN_IDENTITY" "$f"
  done
  codesign --force --timestamp --options runtime --entitlements "$ENT" -s "$MAC_SIGN_IDENTITY" "$APP/Contents/MacOS/SIFileScope"
  codesign --force --timestamp --options runtime --entitlements "$ENT" -s "$MAC_SIGN_IDENTITY" "$APP"
  codesign --verify --deep --strict --verbose=2 "$APP"
  echo "signed with $MAC_SIGN_IDENTITY"
  if [ -n "${APPLE_ID:-}" ] && [ -n "${APPLE_APP_PASSWORD:-}" ] && [ -n "${APPLE_TEAM_ID:-}" ]; then
    ditto -c -k --keepParent "$APP" "$WORK/notarize.zip"
    xcrun notarytool submit "$WORK/notarize.zip" --apple-id "$APPLE_ID" --password "$APPLE_APP_PASSWORD" --team-id "$APPLE_TEAM_ID" --wait --timeout 30m \
      --output-format json | tee "$WORK/notary.json"
    if grep -q '"status" *: *"Accepted"' "$WORK/notary.json"; then
      xcrun stapler staple "$APP" && xcrun stapler validate "$APP"
      spctl --assess --type execute --verbose=2 "$APP"
      NOTARIZED=1; echo "notarized and stapled"
    else
      id=$(grep -o '"id" *: *"[^"]*"' "$WORK/notary.json" | head -1 | cut -d'"' -f4)
      [ -n "$id" ] && xcrun notarytool log "$id" --apple-id "$APPLE_ID" --password "$APPLE_APP_PASSWORD" --team-id "$APPLE_TEAM_ID" || true
      echo "NOTARIZATION FAILED"; exit 1
    fi
  fi
elif command -v codesign >/dev/null; then
  codesign --force -s - "$APP/Contents/Resources/ffmpeg" "$APP/Contents/Resources/ffprobe"
  codesign --force --deep -s - "$APP" && echo "ad-hoc signed (codesign)"
elif command -v rcodesign >/dev/null; then
  rcodesign sign "$APP" >/dev/null && echo "ad-hoc signed (rcodesign)"
else
  echo "WARNING: not signed; Apple Silicon Macs will refuse to run it"
fi
mkdir -p "$OUT"
ZIP="$OUT/SIFileScope-$VER-mac-$ARCH.zip"
rm -f "$ZIP"
if [ "$NOTARIZED" = 1 ]; then
  FIRST="It is signed with an Apple Developer ID and notarized by Apple, so it opens without a warning."
else
  FIRST="The first time, right-click it and choose Open, then Open again (it isn't notarized yet, so macOS asks once).
On macOS 15 or newer, if there is no Open button: System Settings > Privacy & Security > Open Anyway.
Or in Terminal:  xattr -dr com.apple.quarantine \"/Applications/$NAME.app\""
fi
cat > "$WORK/READ ME FIRST.txt" <<TXT
$NAME $VER for Mac ($ARCH)

Drag "$NAME.app" into your Applications folder and open it.
$FIRST

Needs macOS 12 Monterey or newer. FFmpeg and ffprobe with libvmaf are inside the app.
Reports (HTML, PDF, JSON, per-frame CSV) are saved in Documents/SI FileScope/Reports.
TXT
(cd "$WORK" && zip -qry "$OLDPWD/$ZIP" "$NAME.app" "READ ME FIRST.txt")
rm -rf "$WORK"
echo "Built $ZIP"
