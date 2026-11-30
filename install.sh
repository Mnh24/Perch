#!/bin/bash
# Builds and installs Perch.app (menu bar app) into /Applications and opens it.
set -e
cd "$(dirname "$0")"

if ! xcrun -f swiftc >/dev/null 2>&1; then
  echo "Swift compiler not found. Installing Apple's Command Line Tools..."
  xcode-select --install || true
  echo "When that install finishes, run this script again."
  exit 1
fi

# Remove the app's old versions: the first background-only one, and the menu bar app when it was called
# LangSwitch. Its settings and Application Support data are kept; Perch copies them over on first launch.
launchctl bootout "gui/$(id -u)/com.local.langswitch" 2>/dev/null || true
rm -f "$HOME/Library/LaunchAgents/com.local.langswitch.plist"
pkill -x LangSwitch 2>/dev/null || true
rm -rf "$HOME/Applications/LangSwitch.app" "/Applications/LangSwitch.app" 2>/dev/null || true
tccutil reset ListenEvent com.local.langswitch >/dev/null 2>&1 || true
tccutil reset Accessibility com.local.langswitch >/dev/null 2>&1 || true

BUILD="$(mktemp -d)"
APP="$BUILD/Perch.app"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"

echo "Building Perch..."
xcrun swiftc -O -target "$(uname -m)-apple-macos13.0" Sources/*.swift -o "$APP/Contents/MacOS/Perch"

echo "Making icon..."
if xcrun swift makeicon.swift "$BUILD/AppIcon.iconset" 2>/dev/null \
   && iconutil -c icns "$BUILD/AppIcon.iconset" -o "$APP/Contents/Resources/AppIcon.icns" 2>/dev/null; then
  :
else
  echo "(icon skipped)"
fi

cat > "$APP/Contents/Info.plist" <<EOF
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
  <key>CFBundleShortVersionString</key><string>2.0</string>
  <key>CFBundleVersion</key><string>2</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>LSUIElement</key><true/>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSAppleEventsUsageDescription</key><string>Perch uses System Events to switch Dark Mode and auto-hide the Dock.</string>
</dict>
</plist>
EOF

codesign --force --deep --sign - "$APP"

pkill -x Perch 2>/dev/null || true
sleep 1
# Install into the main Applications folder so it shows in Apps/Launchpad and Spotlight
# (falls back to ~/Applications if that folder isn't writable).
if [ -w /Applications ]; then DEST="/Applications"; else DEST="$HOME/Applications"; mkdir -p "$DEST"; fi
rm -rf "$HOME/Applications/Perch.app" "/Applications/Perch.app" 2>/dev/null || true
cp -R "$APP" "$DEST/"
rm -rf "$BUILD"
LSREGISTER=/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister
[ -x "$LSREGISTER" ] && "$LSREGISTER" -f "$DEST/Perch.app" >/dev/null 2>&1 || true

# Clear any old permission entry so macOS asks cleanly for this new build
tccutil reset ListenEvent com.local.perch >/dev/null 2>&1 || true
tccutil reset Accessibility com.local.perch >/dev/null 2>&1 || true

open "$DEST/Perch.app"
echo ""
echo "Done! Perch is in your menu bar (top right) and in $DEST (open it from Apps or Spotlight)."
echo "Turn Perch ON in System Settings > Privacy & Security > Input Monitoring and Accessibility, and choose 'Quit & Reopen' if asked."
