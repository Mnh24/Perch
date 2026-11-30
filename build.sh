#!/bin/bash
# Builds Perch.app into the given folder (default: ./build).
#   bash build.sh                  this Mac's chip only (used by install.sh)
#   bash build.sh --universal      Apple Silicon + Intel (used for releases)
set -e
cd "$(dirname "$0")"

VERSION="2.0"
BUILD_NUMBER="2"

UNIVERSAL=0
OUT="build"
for arg in "$@"; do
  case "$arg" in
    --universal) UNIVERSAL=1 ;;
    *) OUT="$arg" ;;
  esac
done

if ! xcrun -f swiftc >/dev/null 2>&1; then
  echo "Swift compiler not found. Installing Apple's Command Line Tools..."
  xcode-select --install || true
  echo "When that install finishes, run this script again."
  exit 1
fi

APP="$OUT/Perch.app"
TMP="$(mktemp -d)"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

echo "Building Perch $VERSION..."
if [ "$UNIVERSAL" = 1 ]; then
  for arch in arm64 x86_64; do
    xcrun swiftc -O -target "$arch-apple-macos13.0" Sources/*.swift -o "$TMP/Perch-$arch"
  done
  lipo -create "$TMP/Perch-arm64" "$TMP/Perch-x86_64" -output "$APP/Contents/MacOS/Perch"
else
  xcrun swiftc -O -target "$(uname -m)-apple-macos13.0" Sources/*.swift -o "$APP/Contents/MacOS/Perch"
fi

echo "Making icon..."
if xcrun swift makeicon.swift "$TMP/AppIcon.iconset" 2>/dev/null \
   && iconutil -c icns "$TMP/AppIcon.iconset" -o "$APP/Contents/Resources/AppIcon.icns" 2>/dev/null; then
  :
else
  echo "(icon skipped)"
fi

cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>com.local.perch</string>
  <key>CFBundleName</key><string>Perch</string>
  <key>CFBundleDisplayName</key><string>Perch</string>
  <key>CFBundleExecutable</key><string>Perch</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleVersion</key><string>$BUILD_NUMBER</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>LSUIElement</key><true/>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSAppleEventsUsageDescription</key><string>Perch uses System Events to switch Dark Mode and auto-hide the Dock.</string>
</dict>
</plist>
PLIST

codesign --force --deep --sign - "$APP"
rm -rf "$TMP"
echo "Built $APP"
