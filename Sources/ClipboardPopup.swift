// ClipboardPopup — a Win+V style clipboard history: press the shortcut anywhere, pick an item, it gets pasted.

import AppKit
import SwiftUI
import Carbon
import ApplicationServices

// MARK: - Physical key names (follows System Settings › Keyboard › Modifier Keys remapping)

enum KeyNames {
    // HID usages: E0 L-Ctrl, E1 L-Shift, E2 L-Alt/Option, E3 L-Win/Command
    private static let ctrl = 0x7_0000_00E0, alt = 0x7_0000_00E2, win = 0x7_0000_00E3

    /// Physical key → the Mac modifier it acts as, from the user's modifier-key remapping.
    private static let mapping: [Int: Int] = {
        var m: [Int: Int] = [:]
        let keys = (CFPreferencesCopyKeyList(kCFPreferencesAnyApplication, kCFPreferencesCurrentUser,
                                             kCFPreferencesCurrentHost) as? [String]) ?? []
        for k in keys where k.hasPrefix("com.apple.keyboard.modifiermapping") {
            let list = CFPreferencesCopyValue(k as CFString, kCFPreferencesAnyApplication, kCFPreferencesCurrentUser,
                                              kCFPreferencesCurrentHost) as? [[String: Any]] ?? []
            for e in list {
                if let s = (e["HIDKeyboardModifierMappingSrc"] as? NSNumber)?.intValue,
                   let d = (e["HIDKeyboardModifierMappingDst"] as? NSNumber)?.intValue { m[s] = d }
            }
        }
        return m
    }()

    private static func acts(_ physical: Int) -> Int { mapping[physical] ?? physical }

    /// The key on a Windows keyboard that produces this Mac modifier.
    static func physical(forMac mac: Int) -> String {
        for (key, name) in [(win, "Win"), (alt, "Alt"), (ctrl, "Ctrl")] where acts(key) == mac { return name }
        return mac == win ? "⌘" : mac == alt ? "⌥" : "⌃"
    }
    static var command: String { physical(forMac: win) }
    static var option: String { physical(forMac: alt) }
    static var control: String { physical(forMac: ctrl) }

    /// The Mac modifier the physical Ctrl key sends: Command when Ctrl and Win/⌘ are swapped.
    static var ctrlKeyFlag: CGEventFlags {
        switch acts(ctrl) & 0xFF {
        case 0xE3, 0xE7: .maskCommand
        case 0xE2, 0xE6: .maskAlternate
        case 0xE1, 0xE5: .maskShift
        default: .maskControl
        }
    }

    /// True when the Win key types like ⌥ Option (so Win+V is ⌥V).
    static var winIsOption: Bool { acts(win) == alt }
}

// MARK: - Shortcut

enum ClipShortcut: String, CaseIterable, Identifiable {
    case cmdShiftV, ctrlOptV, optV, ctrlShiftV, off
    var id: String { rawValue }

    var label: String {
        switch self {
        case .cmdShiftV: "⌘⇧V"
        case .ctrlOptV: "⌃⌥V"
        case .optV: "⌥V"
        case .ctrlShiftV: "⌃⇧V"
        case .off: "Off"
        }
    }

    /// The same keys as written on a Windows keyboard, taking modifier remapping into account.
    var windowsLabel: String {
        switch self {
        case .cmdShiftV: "\(KeyNames.command) + Shift + V"
        case .ctrlOptV: "\(KeyNames.control) + \(KeyNames.option) + V"
        case .optV: "\(KeyNames.option) + V"
        case .ctrlShiftV: "\(KeyNames.control) + Shift + V"
        case .off: "Off"
        }
    }

    /// Win+V when the Win key acts as ⌥; otherwise Win+Shift+V (plain ⌘V is Paste on a Mac).
    static var recommended: ClipShortcut { KeyNames.winIsOption ? .optV : .cmdShiftV }

    var carbon: (key: UInt32, mods: UInt32)? {
        let v = UInt32(kVK_ANSI_V)
        switch self {
        case .cmdShiftV: return (v, UInt32(cmdKey | shiftKey))
        case .ctrlOptV: return (v, UInt32(controlKey | optionKey))
        case .optV: return (v, UInt32(optionKey))
        case .ctrlShiftV: return (v, UInt32(controlKey | shiftKey))
        case .off: return nil
        }
    }
}

private var clipTap: CFMachPort?
private var clipTapShortcut: ClipShortcut = .off

/// Catches the shortcut before the app you're typing in sees it, so Win+V never types "√".
/// Needs Accessibility; until then the Carbon hotkey below is used.
private let clipTapCallback: CGEventTapCallBack = { _, type, event, _ in
    if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
        if let t = clipTap { CGEvent.tapEnable(tap: t, enable: true) }
        return Unmanaged.passUnretained(event)
    }
    guard type == .keyDown, event.getIntegerValueField(.keyboardEventKeycode) == Int64(kVK_ANSI_V),
          let want = clipTapShortcut.cgFlags else { return Unmanaged.passUnretained(event) }
    let mods: CGEventFlags = [.maskCommand, .maskAlternate, .maskControl, .maskShift]
    guard event.flags.intersection(mods) == want else { return Unmanaged.passUnretained(event) }
    if event.getIntegerValueField(.keyboardEventAutorepeat) == 0 {
        Task { @MainActor in ClipboardPopup.shared.toggle() }
    }
    return nil   // swallow it
}

extension ClipShortcut {
    var cgFlags: CGEventFlags? {
        switch self {
        case .cmdShiftV: [.maskCommand, .maskShift]
        case .ctrlOptV: [.maskControl, .maskAlternate]
        case .optV: [.maskAlternate]
        case .ctrlShiftV: [.maskControl, .maskShift]
        case .off: nil
        }
    }
}

/// System-wide hotkey (Carbon RegisterEventHotKey: needs no permission and doesn't type a "V").
enum ClipHotKey {
    private static var ref: EventHotKeyRef?
    private static var handlerInstalled = false

    /// Starts the intercepting tap once Accessibility is allowed (called every few seconds).
    static func ensureTap() {
        guard clipTap == nil, clipTapShortcut != .off, AXIsProcessTrusted() else { return }
        let mask = CGEventMask(1 << CGEventType.keyDown.rawValue)
        guard let t = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap, options: .defaultTap,
                                        eventsOfInterest: mask, callback: clipTapCallback, userInfo: nil) else { return }
        clipTap = t
        CFRunLoopAddSource(CFRunLoopGetMain(), CFMachPortCreateRunLoopSource(kCFAllocatorDefault, t, 0), .commonModes)
        CGEvent.tapEnable(tap: t, enable: true)
    }

    /// The clipboard history shortcut in use.
    static var shortcut: ClipShortcut { clipTapShortcut }

    static func register(_ shortcut: ClipShortcut) {
        clipTapShortcut = shortcut
        ensureTap()
        if let ref { UnregisterEventHotKey(ref); self.ref = nil }
        guard let (key, mods) = shortcut.carbon else { return }
        if !handlerInstalled {
            var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
            InstallEventHandler(GetApplicationEventTarget(), { _, _, _ in
                Task { @MainActor in ClipboardPopup.shared.toggle() }
                return noErr
            }, 1, &spec, nil, nil)
            handlerInstalled = true
        }
        let id = EventHotKeyID(signature: OSType(0x4C53_4356), id: 1)   // 'LSCV'
        RegisterEventHotKey(key, mods, id, GetApplicationEventTarget(), 0, &ref)
    }
}

// MARK: - Popup controller

@MainActor final class PopupState: ObservableObject {
    @Published var query = ""
    @Published var selected = 0
    @Published var trusted = true
}

final class KeyPanel: NSPanel {
    override var canBecomeKey: Bool { true }
}

@MainActor final class ClipboardPopup: NSObject, NSWindowDelegate {
    static let shared = ClipboardPopup()
    let state = PopupState()
    private var panel: KeyPanel?
    private var monitors: [Any] = []

    var isShown: Bool { panel?.isVisible == true }

    private var lastToggle = Date.distantPast

    func toggle() {
        // The tap and the Carbon hotkey can both report one key press; act on it once.
        guard Date().timeIntervalSince(lastToggle) > 0.3 else { return }
        lastToggle = Date()
        isShown ? close() : show()
    }

    /// Items in display order: pinned first, then newest, filtered by the search text.
    var visibleItems: [ClipItem] {
        let all = Tools.shared.clips.filter(\.pinned) + Tools.shared.clips.filter { !$0.pinned }
        let q = state.query.trimmingCharacters(in: .whitespaces)
        return q.isEmpty ? all : all.filter {
            $0.label.localizedCaseInsensitiveContains(q) || ($0.app ?? "").localizedCaseInsensitiveContains(q)
        }
    }

    /// Accessibility lets Perch find the text cursor and press ⌘V in the app you're typing in.
    static var trusted: Bool { AXIsProcessTrusted() }

    static func requestTrust() {
        let opts = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary
        _ = AXIsProcessTrustedWithOptions(opts)
        NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility")!)
    }

    func show() {
        state.query = ""
        state.selected = 0
        state.trusted = ClipboardPopup.trusted
        let p = panel ?? makePanel()
        panel = p
        p.setFrameOrigin(origin(for: p.frame.size))
        p.makeKeyAndOrderFront(nil)
        startMonitors()
    }

    /// Opens just below the text cursor of the app you're typing in (like Win+V); if that can't be
    /// found, at the mouse pointer. Always kept fully on screen.
    private func origin(for size: NSSize) -> NSPoint {
        let anchor = ClipboardPopup.caretRect() ?? NSRect(origin: NSEvent.mouseLocation, size: .zero)
        let probe = NSPoint(x: anchor.midX, y: anchor.midY)
        let screen = NSScreen.screens.first { NSMouseInRect(probe, $0.frame, false) } ?? NSScreen.main
        guard let area = screen?.visibleFrame else { return .zero }
        var x = anchor.minX
        var y = anchor.minY - 6 - size.height                        // below the cursor
        if y < area.minY { y = anchor.maxY + 6 }                     // no room: above it
        x = min(max(x, area.minX + 8), area.maxX - size.width - 8)
        y = min(max(y, area.minY + 8), area.maxY - size.height - 8)
        return NSPoint(x: x, y: y)
    }

    /// Screen rectangle (Cocoa coordinates) of the text cursor in the focused app, via Accessibility.
    static func caretRect() -> NSRect? {
        guard trusted else { return nil }
        let system = AXUIElementCreateSystemWide()
        var focused: CFTypeRef?
        guard AXUIElementCopyAttributeValue(system, kAXFocusedUIElementAttribute as CFString, &focused) == .success,
              let focused, CFGetTypeID(focused) == AXUIElementGetTypeID() else { return nil }
        let el = focused as! AXUIElement
        var rect = CGRect.null
        var range: CFTypeRef?
        if AXUIElementCopyAttributeValue(el, kAXSelectedTextRangeAttribute as CFString, &range) == .success, let range {
            var bounds: CFTypeRef?
            if AXUIElementCopyParameterizedAttributeValue(el, kAXBoundsForRangeParameterizedAttribute as CFString, range, &bounds) == .success,
               let bounds, CFGetTypeID(bounds) == AXValueGetTypeID() {
                AXValueGetValue(bounds as! AXValue, .cgRect, &rect)
            }
        }
        if rect.isNull || (rect.width == 0 && rect.height == 0 && rect.origin == .zero) {
            // No caret position: use the focused field's own frame.
            var pos: CFTypeRef?, size: CFTypeRef?
            guard AXUIElementCopyAttributeValue(el, kAXPositionAttribute as CFString, &pos) == .success,
                  AXUIElementCopyAttributeValue(el, kAXSizeAttribute as CFString, &size) == .success,
                  let pos, let size else { return nil }
            var p = CGPoint.zero, s = CGSize.zero
            AXValueGetValue(pos as! AXValue, .cgPoint, &p)
            AXValueGetValue(size as! AXValue, .cgSize, &s)
            rect = CGRect(x: p.x, y: p.y, width: min(s.width, 1), height: min(s.height, 24))
        }
        // Accessibility uses top-left origin on the main screen; Cocoa uses bottom-left.
        guard let mainHeight = NSScreen.screens.first?.frame.height else { return nil }
        return NSRect(x: rect.minX, y: mainHeight - rect.maxY, width: rect.width, height: rect.height)
    }

    func close() {
        monitors.forEach { NSEvent.removeMonitor($0) }
        monitors = []
        panel?.orderOut(nil)
    }

    nonisolated func windowDidResignKey(_ notification: Notification) {
        Task { @MainActor in ClipboardPopup.shared.close() }
    }

    private func makePanel() -> KeyPanel {
        // Non-activating: the app you were typing in stays in front, so the paste lands there.
        let p = KeyPanel(contentRect: NSRect(x: 0, y: 0, width: 420, height: 480),
                         styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        p.isOpaque = false
        p.backgroundColor = .clear
        p.hasShadow = true
        p.level = .popUpMenu
        p.isReleasedWhenClosed = false
        p.hidesOnDeactivate = false
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient]
        p.delegate = self
        let effect = NSVisualEffectView()
        effect.material = .popover
        effect.state = .active
        effect.blendingMode = .behindWindow
        effect.maskImage = roundedMask(radius: 14)
        let host = NSHostingView(rootView: ClipboardPopupView(tools: Tools.shared, state: state))
        host.translatesAutoresizingMaskIntoConstraints = false
        effect.addSubview(host)
        NSLayoutConstraint.activate([
            host.leadingAnchor.constraint(equalTo: effect.leadingAnchor),
            host.trailingAnchor.constraint(equalTo: effect.trailingAnchor),
            host.topAnchor.constraint(equalTo: effect.topAnchor),
            host.bottomAnchor.constraint(equalTo: effect.bottomAnchor),
        ])
        p.contentView = effect
        return p
    }

    private func startMonitors() {
        guard monitors.isEmpty else { return }
        if let m = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown], handler: { _ in
            Task { @MainActor in ClipboardPopup.shared.close() }
        }) { monitors.append(m) }
        if let m = NSEvent.addLocalMonitorForEvents(matching: [.keyDown], handler: { e in
            let code = e.keyCode, cmd = e.modifierFlags.contains(.command), chars = e.charactersIgnoringModifiers
            let handled = MainActor.assumeIsolated { ClipboardPopup.shared.handleKey(code, command: cmd, chars: chars) }
            return handled ? nil : e
        }) { monitors.append(m) }
    }

    /// Arrow keys move, Return pastes, Esc closes, ⌘1–⌘9 paste that item; everything else types into search.
    private func handleKey(_ keyCode: UInt16, command: Bool, chars: String?) -> Bool {
        let items = visibleItems
        switch keyCode {
        case 53: close(); return true                                         // esc
        case 125: state.selected = min(state.selected + 1, max(items.count - 1, 0)); return true   // down
        case 126: state.selected = max(state.selected - 1, 0); return true    // up
        case 36, 76:                                                          // return / enter
            if items.indices.contains(state.selected) { paste(items[state.selected]) }
            return true
        default:
            if command, let c = chars, let n = Int(c), (1...9).contains(n) {
                if items.indices.contains(n - 1) { paste(items[n - 1]) }
                return true
            }
            return false
        }
    }

    func paste(_ item: ClipItem) {
        Tools.shared.writeToPasteboard(item)
        close()
        guard Tools.shared.clipAutoPaste else { HUD.shared.show(short: "📋", name: "Copied"); return }
        if ClipboardPopup.trusted {
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.12) { ClipboardPopup.sendCommandV() }
        } else {
            HUD.shared.show(short: "📋", name: "Copied — press \(KeyNames.command)+V to paste")
        }
    }

    private nonisolated static func sendCommandV() {
        let src = CGEventSource(stateID: .combinedSessionState)
        for down in [true, false] {
            let e = CGEvent(keyboardEventSource: src, virtualKey: CGKeyCode(kVK_ANSI_V), keyDown: down)
            e?.flags = .maskCommand
            e?.post(tap: .cghidEventTap)
        }
    }
}

func roundedMask(radius: CGFloat) -> NSImage {
    let size = NSSize(width: radius * 2 + 1, height: radius * 2 + 1)
    let img = NSImage(size: size, flipped: false) { r in
        NSColor.black.setFill()
        NSBezierPath(roundedRect: r, xRadius: radius, yRadius: radius).fill()
        return true
    }
    img.capInsets = NSEdgeInsets(top: radius, left: radius, bottom: radius, right: radius)
    img.resizingMode = .stretch
    return img
}

// MARK: - Popup view

struct ClipboardPopupView: View {
    @ObservedObject var tools: Tools
    @ObservedObject var state: PopupState
    @FocusState private var searchFocused: Bool

    private var items: [ClipItem] { ClipboardPopup.shared.visibleItems }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Image(systemName: "doc.on.clipboard").foregroundStyle(Color.accentColor)
                Text("Clipboard History").font(.system(size: 14, weight: .bold))
                Spacer()
                if tools.clips.contains(where: { !$0.pinned }) {
                    Button("Clear all") { tools.clearClips() }
                        .buttonStyle(.plain).font(.system(size: 11)).foregroundStyle(.secondary)
                        .help("Removes everything except pinned items")
                }
            }
            HStack(spacing: 6) {
                Image(systemName: "magnifyingglass").foregroundStyle(.secondary)
                TextField("Search", text: $state.query)
                    .textFieldStyle(.plain)
                    .focused($searchFocused)
                    .onChange(of: state.query) { _ in state.selected = 0 }
            }
            .padding(7)
            .background(RoundedRectangle(cornerRadius: 8).fill(Color.primary.opacity(0.07)))

            if !tools.clipboardOn {
                empty("Clipboard history is off", "Turn it on in Perch Settings.")
            } else if items.isEmpty {
                empty(state.query.isEmpty ? "Nothing copied yet" : "No matches",
                      state.query.isEmpty ? "Copy text or images, or take a screenshot." : "Try a different search.")
            } else {
                ScrollViewReader { proxy in
                    ScrollView {
                        VStack(spacing: 4) {
                            ForEach(Array(items.enumerated()), id: \.element.id) { i, item in
                                row(item, index: i).id(item.id)
                            }
                        }
                    }
                    .onChange(of: state.selected) { s in
                        if items.indices.contains(s) { withAnimation(.easeOut(duration: 0.1)) { proxy.scrollTo(items[s].id) } }
                    }
                }
            }
            if tools.clipAutoPaste && !state.trusted {
                HStack(spacing: 8) {
                    Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(Color.orange)
                    Text("To type the item into your app, allow Perch in Accessibility. Until then it's only copied.")
                        .font(.system(size: 11)).fixedSize(horizontal: false, vertical: true)
                    Spacer(minLength: 0)
                    Button("Allow…") { ClipboardPopup.shared.close(); ClipboardPopup.requestTrust() }.controlSize(.small)
                }
                .padding(8)
                .background(RoundedRectangle(cornerRadius: 8).fill(Color.orange.opacity(0.12)))
            }
            Text("↑↓ choose · ↩ paste · \(KeyNames.command)+1–9 quick paste · esc close")
                .font(.system(size: 10)).foregroundStyle(.tertiary).frame(maxWidth: .infinity)
        }
        .padding(14)
        .frame(width: 420, height: 480)
        .onAppear { searchFocused = true }
    }

    private func empty(_ title: String, _ sub: String) -> some View {
        VStack(spacing: 6) {
            Spacer()
            Image(systemName: "clipboard").font(.system(size: 28)).foregroundStyle(.tertiary)
            Text(title).font(.system(size: 13, weight: .semibold))
            Text(sub).font(.system(size: 11)).foregroundStyle(.secondary)
            Spacer()
        }
        .frame(maxWidth: .infinity)
    }

    private func row(_ item: ClipItem, index: Int) -> some View {
        let sel = index == state.selected
        return HStack(alignment: .top, spacing: 8) {
            Text(index < 9 ? "\(index + 1)" : "")
                .font(.system(size: 10, weight: .semibold).monospacedDigit())
                .foregroundStyle(sel ? Color.white.opacity(0.8) : Color.secondary)
                .frame(width: 12)
                .padding(.top, 2)
            VStack(alignment: .leading, spacing: 3) {
                if let f = item.imageFile {
                    HStack(spacing: 8) {
                        if let img = ClipStore.image(f) {
                            let aspect = img.size.height > 0 ? img.size.width / img.size.height : 1
                            let h: CGFloat = min(70, 150 / max(aspect, 0.01))
                            Image(nsImage: img).resizable()
                                .frame(width: h * aspect, height: h)
                                .clipShape(RoundedRectangle(cornerRadius: 5))
                                .overlay(RoundedRectangle(cornerRadius: 5).stroke(Color.primary.opacity(0.15)))
                        }
                        Text(item.label).font(.system(size: 12))
                        Spacer(minLength: 0)
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                } else {
                    Text(item.text.trimmingCharacters(in: .whitespacesAndNewlines))
                        .font(.system(size: 12)).lineLimit(2).truncationMode(.tail)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                HStack(spacing: 4) {
                    if item.pinned { Image(systemName: "pin.fill").font(.system(size: 8)) }
                    if let app = item.app, !(item.isImage && app == "Screenshot") { Text(app); Text("·") }
                    Text(item.date, style: .relative)
                }
                .font(.system(size: 10))
                .foregroundStyle(sel ? Color.white.opacity(0.75) : Color.secondary)
            }
            VStack(spacing: 6) {
                Button { tools.togglePin(item) } label: {
                    Image(systemName: item.pinned ? "pin.fill" : "pin").font(.system(size: 11))
                }
                .buttonStyle(.plain).help(item.pinned ? "Unpin" : "Pin (kept when you clear)")
                Button { tools.removeClip(item) } label: {
                    Image(systemName: "xmark").font(.system(size: 10, weight: .semibold))
                }
                .buttonStyle(.plain).help("Remove from history")
            }
            .foregroundStyle(sel ? Color.white.opacity(0.85) : Color.secondary)
        }
        .padding(.vertical, 7).padding(.horizontal, 8)
        .foregroundStyle(sel ? Color.white : Color.primary)
        .background(RoundedRectangle(cornerRadius: 8).fill(sel ? Color.accentColor : Color.primary.opacity(0.05)))
        .contentShape(Rectangle())
        .onTapGesture { ClipboardPopup.shared.paste(item) }
        .onHover { if $0 { state.selected = index } }
    }
}
