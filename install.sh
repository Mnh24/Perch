#!/bin/bash
# Builds and installs Perch.app (menu bar app) into /Applications and opens it.
set -e
cd "$(dirname "$0")"

# Remove the app's old versions: the first background-only one, and the menu bar app when it was called
# LangSwitch. Its settings and Application Support data are kept; Perch copies them over on first launch.
launchctl bootout "gui/$(id -u)/com.local.langswitch" 2>/dev/null || true
rm -f "$HOME/Library/LaunchAgents/com.local.langswitch.plist"
pkill -x LangSwitch 2>/dev/null || true
rm -rf "$HOME/Applications/LangSwitch.app" "/Applications/LangSwitch.app" 2>/dev/null || true
tccutil reset ListenEvent com.local.langswitch >/dev/null 2>&1 || true
tccutil reset Accessibility com.local.langswitch >/dev/null 2>&1 || true

BUILD="$(mktemp -d)"
bash build.sh "$BUILD"
APP="$BUILD/Perch.app"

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
