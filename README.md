# Perch

A menu bar toolbox for macOS. Click the language code in the menu bar to open a dashboard of live system
stats and everyday tools.

**On Windows?** See [Perch for Windows](windows/README.md).

## What's inside

**Keyboard**
- Switch keyboard language with a tap of Ctrl + Alt (or Alt + Shift / Ctrl + Shift), with an on-screen popup
- Add or remove keyboard languages from inside the app
- Language per app: remembers the language you use in each app and switches back to it
- Fix Layout (⌥⌘T): converts text typed in the wrong layout, e.g. English keys → Kurdish
- Text snippets: type a short code like `;date` and it expands anywhere
- Terminal Ctrl: with Ctrl swapped to ⌘, Ctrl+C stops a command in Terminal, iTerm, Ghostty, Warp and other
  terminals (and the terminals inside Claude, VS Code and Cursor), and Ctrl+D/Z/L/R/A/E/U/W/K work too; copy with Ctrl+Shift+C, Ctrl+V still pastes

**Clipboard**
- Win + V style clipboard history (default ⌥V when the Win key acts as Option, otherwise ⌘⇧V)
- Opens at your text cursor; arrows + Enter (or a click) types the item into the app you're using
- Keeps text, copied images and new screenshots; pin, search, remembered after restart
- Skips anything password managers mark as secret

**Windows and screens**
- Window snapping with the keyboard: halves, maximize, center, restore, move to the other monitor
- Ctrl + mouse wheel zooms the app you're using in or out, like on Windows (also with Ctrl remapped to ⌘)
- Display brightness (DDC/CI for external monitors), resolution, Reduce White Point, monitor input switching
- Night Shift with adjustable warmth

**System**
- CPU, memory, network, disk, GPU, temperatures and fan speed, top processes
- Claude Code token usage from its local logs
- Audio output device and volume, apps playing sound
- Bluetooth battery levels, network details (router, DNS, public IP on request, ping), speed test

**Quick Tools** (each can be configured or hidden with Edit / right-click)
- Keep Awake, Dark Mode, Night Shift, Mute Mic, Hide Dock, Hide Desktop Icons, Ctrl Zoom, Terminal Ctrl, Color Picker, Eject Disks,
  Lock, Sleep Screen, Screensaver, Speed Test, Copy Text from screen (OCR), Timer, Empty Trash,
  Clean old Downloads, Flush DNS, Mouse scroll direction
- World clocks and a quick-notes scratchpad

## Download

Get `Perch-x.y.zip` from the [Releases](../../releases) page, unzip it and move **Perch.app** to
`/Applications`. It runs on Apple Silicon and Intel Macs with macOS 13 or later.

Perch isn't notarized by Apple, so the first time macOS will say it can't check it. Either right-click
Perch.app › **Open** › **Open**, or run:

```bash
xattr -dr com.apple.quarantine /Applications/Perch.app
```

## Build from source

Needs macOS 13 or later and Apple's Command Line Tools (the script offers to install them).

```bash
bash install.sh
```

It builds Perch from source, installs it to `/Applications` and opens it. `bash build.sh --universal`
only builds the app (Apple Silicon + Intel) into `build/`, as used for releases.

## Permissions

After installing, allow Perch in
**System Settings › Privacy & Security**:

- **Input Monitoring**: for the language-switch shortcut
- **Accessibility**: for Win + V, typing clipboard items, window snapping, snippets and Fix Layout

Some tools ask for more the first time you use them (Screen Recording for Copy Text, Automation for
Dark Mode / Dock / Empty Trash).

To remove it and all its settings:

```bash
bash uninstall.sh
```

## Notes

- Perch is built with `swiftc` from the files in `Sources/`; there is no Xcode project.
- It is signed ad hoc, so macOS asks for permissions again after each rebuild.
- Clipboard history and notes are stored in `~/Library/Application Support/Perch/`, readable only by you.
