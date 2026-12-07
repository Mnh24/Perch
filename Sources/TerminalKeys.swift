// TerminalKeys — when the physical Ctrl key is remapped to ⌘ (the usual Windows-keyboard setup), it
// can't send Control, so Ctrl+C can't stop a command in a terminal. In terminal apps this turns
// Ctrl + key back into a real Control key (Ctrl+C, D, Z, L, R, A, E, U, W, K…), and moves the terminal's
// own ⌘ shortcuts to Ctrl + Shift, like Windows Terminal: Ctrl+Shift+C copies, Ctrl+Shift+T opens a tab.
// Ctrl+V still pastes. Also inside the built-in terminals of Claude, VS Code and Cursor, while that terminal
// has the keyboard focus (elsewhere in those apps Ctrl+C keeps copying).

import CoreGraphics
import Carbon
import ApplicationServices

enum TerminalKeys {
    /// Terminal apps it applies in.
    static let bundles: Set<String> = [
        "com.apple.Terminal", "com.googlecode.iterm2", "dev.warp.Warp-Stable", "dev.warp.Warp",
        "com.mitchellh.ghostty", "net.kovidgoyal.kitty", "org.alacritty", "io.alacritty",
        "com.github.wez.wezterm", "co.zeit.hyper", "org.tabby", "com.raphaelamorim.rio", "dev.commandline.waveterm",
    ]

    /// Apps with a built-in xterm.js terminal: the keys change only while that terminal has focus.
    static let hosts: Set<String> = [
        "com.anthropic.claudefordesktop", "com.microsoft.VSCode", "com.microsoft.VSCodeInsiders",
        "com.todesktop.230313mzl4w4u92", "com.vscodium", "com.exafunction.windsurf",
    ]

    /// Asks an Electron app to build its accessibility tree, so the focused element can be read.
    static func exposeAccessibility(pid: pid_t) {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.2)
        AXUIElementSetAttributeValue(app, "AXManualAccessibility" as CFString, kCFBooleanTrue)
    }

    /// True when the keyboard focus in this app is a built-in terminal (xterm.js's input box).
    /// Short timeouts: this runs inside the event tap, which macOS turns off if it stalls.
    static func terminalFocused(pid: pid_t) -> Bool {
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.1)
        var focused: AnyObject?
        guard AXUIElementCopyAttributeValue(app, kAXFocusedUIElementAttribute as CFString, &focused) == .success,
              let focused, CFGetTypeID(focused) == AXUIElementGetTypeID() else { return false }
        let element = focused as! AXUIElement
        AXUIElementSetMessagingTimeout(element, 0.1)
        var classes: AnyObject?
        AXUIElementCopyAttributeValue(element, "AXDOMClassList" as CFString, &classes)
        return (classes as? [String])?.contains("xterm-helper-textarea") ?? false
    }

    /// Key code → the character on that key (US layout), for letters and the [ \ ] keys that have
    /// Control codes (Ctrl+[ is Esc, Ctrl+\ quits).
    static let keys: [Int: Character] = [
        kVK_ANSI_A: "a", kVK_ANSI_B: "b", kVK_ANSI_C: "c", kVK_ANSI_D: "d", kVK_ANSI_E: "e", kVK_ANSI_F: "f",
        kVK_ANSI_G: "g", kVK_ANSI_H: "h", kVK_ANSI_I: "i", kVK_ANSI_J: "j", kVK_ANSI_K: "k", kVK_ANSI_L: "l",
        kVK_ANSI_M: "m", kVK_ANSI_N: "n", kVK_ANSI_O: "o", kVK_ANSI_P: "p", kVK_ANSI_Q: "q", kVK_ANSI_R: "r",
        kVK_ANSI_S: "s", kVK_ANSI_T: "t", kVK_ANSI_U: "u", kVK_ANSI_V: "v", kVK_ANSI_W: "w", kVK_ANSI_X: "x",
        kVK_ANSI_Y: "y", kVK_ANSI_Z: "z",
        kVK_ANSI_LeftBracket: "[", kVK_ANSI_Backslash: "\\", kVK_ANSI_RightBracket: "]",
    ]

    enum Remap: Equatable {
        case control(UniChar)   // send ⌃ + key, typing this Control character
        case command(UniChar)   // send ⌘ + key (Shift dropped), typing this character
    }

    /// What a key press should become in a terminal, or nil to leave it alone.
    /// `mods` is the event's ⌘⌥⌃⇧ flags; `ctrlFlag` is the Mac modifier the physical Ctrl key sends.
    /// `keepCmdShiftV` leaves Ctrl+Shift+V alone when it's the clipboard history shortcut.
    static func remap(code: Int, mods: CGEventFlags, ctrlFlag: CGEventFlags, keepCmdShiftV: Bool) -> Remap? {
        guard ctrlFlag == .maskCommand, let ch = keys[code], let ascii = ch.asciiValue else { return nil }
        if mods == .maskCommand {
            if code == kVK_ANSI_V { return nil }   // Ctrl+V keeps pasting, like Windows Terminal
            return .control(UniChar(ascii & 0x1F))
        }
        if mods == [.maskCommand, .maskShift], ch.isLetter {
            if code == kVK_ANSI_V, keepCmdShiftV { return nil }
            return .command(UniChar(ascii))
        }
        return nil
    }

    // Device-dependent modifier bits (IOKit NX_DEVICE…KEYMASK): apps can read which side was pressed.
    private static let lCtrl: UInt64 = 0x1, rCtrl: UInt64 = 0x2000
    private static let lShift: UInt64 = 0x2, rShift: UInt64 = 0x4
    private static let lCmd: UInt64 = 0x8, rCmd: UInt64 = 0x10

    /// The event flags after the remap.
    static func flags(_ r: Remap, from old: CGEventFlags) -> CGEventFlags {
        var raw = old.rawValue
        switch r {
        case .control:
            let right = raw & rCmd != 0
            raw &= ~(CGEventFlags.maskCommand.rawValue | lCmd | rCmd)
            raw |= CGEventFlags.maskControl.rawValue | (right ? rCtrl : lCtrl)
        case .command:
            raw &= ~(CGEventFlags.maskShift.rawValue | lShift | rShift)
        }
        return CGEventFlags(rawValue: raw)
    }

    static func apply(_ r: Remap, to event: CGEvent) {
        event.flags = flags(r, from: event.flags)
        var ch: UniChar
        switch r {
        case .control(let c), .command(let c): ch = c
        }
        event.keyboardSetUnicodeString(stringLength: 1, unicodeString: &ch)
    }
}
