#!/bin/bash
# Removes Perch (and its earlier name, LangSwitch) completely, including settings and saved data.
pkill -x Perch 2>/dev/null || true
pkill -x LangSwitch 2>/dev/null || true
launchctl bootout "gui/$(id -u)/com.local.langswitch" 2>/dev/null || true
rm -f "$HOME/Library/LaunchAgents/com.local.langswitch.plist"
rm -rf "$HOME/Library/Application Support/Perch" "$HOME/Library/Application Support/LangSwitch"
rm -rf "$HOME/Applications/Perch.app" "/Applications/Perch.app" "$HOME/Applications/LangSwitch.app" "/Applications/LangSwitch.app"
for id in com.local.perch com.local.langswitch; do
  tccutil reset ListenEvent "$id" >/dev/null 2>&1 || true
  tccutil reset Accessibility "$id" >/dev/null 2>&1 || true
  defaults delete "$id" >/dev/null 2>&1 || true
done
echo "Perch removed."
