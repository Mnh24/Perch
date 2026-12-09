# Perch for Windows

A system tray toolbox for Windows 10 and 11, ported from the macOS app. Click the language code in the
tray to open a dashboard of live system stats and everyday tools.

## Download

Get it from the [Releases](../../../releases) page:

- **Perch-x.y.z-windows-x64.zip**: unzip anywhere and run `Perch.exe`. Works on any 64-bit Windows 10 or 11.
- **Perch-x.y.z-windows-x64-small.zip**: much smaller, needs the
  [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).

Perch isn't code-signed, so SmartScreen may say it's unrecognised: choose **More info › Run anyway**.
It doesn't need administrator rights. The first run turns on **Start at login** (you can switch it off in Settings).

## What's inside

**Keyboard**
- Switch keyboard language with a tap of Ctrl + Alt (or Alt + Shift / Ctrl + Shift), with an on-screen popup
- Add or remove keyboard languages from inside the app (it edits Windows' language list)
- Language per app: remembers the language you use in each app and switches back to it
- Fix Layout (Win + Alt + T): converts selected text typed in the wrong layout, e.g. English keys → Kurdish
- Text snippets: type a short code like `;date` and it expands anywhere

**Clipboard**
- Clipboard history with its own popup (Alt + V by default; Ctrl + Shift + V, Ctrl + Alt + V, or Win + V to replace Windows' own)
- Opens at your text cursor; arrows + Enter (or a click) types the item into the app you're using; Ctrl + 1–9 quick paste
- Keeps text, copied images and new screenshots; pin, search, remembered after restart
- Skips anything password managers mark as private

**Windows and screens**
- Window snapping with the keyboard: halves, maximize, center, restore, move to the other monitor (Ctrl + Alt + arrows by default)
- Display brightness (DDC/CI for external monitors, WMI for laptop panels), resolution, Reduce White Point, monitor input switching
- Night Light with adjustable warmth (works on every monitor)

**System**
- CPU (per core), memory, network, disk, GPU, temperatures and NVIDIA fan speed, top apps
- Claude Code token usage from its local logs
- Audio output device and volume, apps playing sound
- Bluetooth battery levels, network details (router, DNS, public IP on request, ping), speed test

**Quick Tools** (each can be configured or hidden with Edit / right-click)
- Keep Awake, Dark Mode, Night Light, Mute Mic, Hide Taskbar, Hide Desktop Icons, Color Picker, Eject Disks,
  Lock, Screen Off, Screensaver, Speed Test, Copy Text from screen (OCR), Timer, Empty Recycle Bin,
  Clean old Downloads, Flush DNS, Mouse scroll direction
- World clocks and a quick-notes scratchpad

Two macOS-only tools aren't in the Windows version because Windows already behaves that way:
**Ctrl Zoom** (Ctrl + mouse wheel already zooms in Windows apps) and **Terminal Ctrl** (Ctrl isn't swapped with ⌘ on Windows).

## Build from source

Needs the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet publish windows/Perch/Perch.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o out
```

GitHub Actions builds every push to `windows/` (see `.github/workflows/windows.yml`); pushing a tag like
`win-v2.2.0` publishes a release with both zips.

## Notes

- Settings, clipboard history and notes are stored in `%APPDATA%\Perch\`. Delete that folder to reset Perch.
- Keyboard features use low-level keyboard hooks. They don't reach apps running as administrator unless Perch
  is started as administrator too.
- If you pick Alt + Shift or Ctrl + Shift for language switching, turn off Windows' own switching hot key
  (Settings has a link) so it doesn't switch twice.
