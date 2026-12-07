// KeyboardTools — window snapping, language per app, wrong-layout fixer, text snippets and mouse
// scroll direction. They share one event tap, which needs Accessibility permission.

import AppKit
import Carbon
import ApplicationServices

// MARK: - Settings

enum SnapKeys: String, CaseIterable, Identifiable {
    case ctrlOpt, optCmd, opt
    var id: String { rawValue }
    var flags: CGEventFlags {
        switch self {
        case .ctrlOpt: [.maskControl, .maskAlternate]
        case .optCmd: [.maskAlternate, .maskCommand]
        case .opt: [.maskAlternate]
        }
    }
    var label: String {
        switch self {
        case .ctrlOpt: "⌃⌥ + arrows  (\(KeyNames.control) + \(KeyNames.option))"
        case .optCmd: "⌥⌘ + arrows  (\(KeyNames.option) + \(KeyNames.command))"
        case .opt: "⌥ + arrows  (\(KeyNames.option))"
        }
    }
    var short: String {
        switch self {
        case .ctrlOpt: "\(KeyNames.control)+\(KeyNames.option)"
        case .optCmd: "\(KeyNames.option)+\(KeyNames.command)"
        case .opt: KeyNames.option
        }
    }
    /// Win+Ctrl on a remapped Windows keyboard, ⌃⌥ (the usual Mac choice) otherwise.
    static var recommended: SnapKeys { KeyNames.winIsOption ? .optCmd : .ctrlOpt }
}

struct Snippet: Codable, Identifiable, Equatable {
    var id = UUID()
    var trigger: String
    var text: String
}

@MainActor final class KeyTools: ObservableObject {
    static let shared = KeyTools()
    private let d = UserDefaults.standard

    @Published var snapOn: Bool { didSet { d.set(snapOn, forKey: "snapOn") } }
    @Published var snapKeys: SnapKeys { didSet { d.set(snapKeys.rawValue, forKey: "snapKeys") } }
    @Published var appLanguageOn: Bool { didSet { d.set(appLanguageOn, forKey: "appLanguageOn") } }
    @Published var appLanguages: [String: String] { didSet { d.set(appLanguages, forKey: "appLanguages") } }
    @Published var fixLayoutOn: Bool { didSet { d.set(fixLayoutOn, forKey: "fixLayoutOn") } }
    @Published var snippetsOn: Bool { didSet { d.set(snippetsOn, forKey: "snippetsOn") } }
    @Published var snippets: [Snippet] {
        didSet { if let data = try? JSONEncoder().encode(snippets) { d.set(data, forKey: "snippets") } }
    }
    @Published var reverseMouse: Bool { didSet { d.set(reverseMouse, forKey: "reverseMouse") } }
    @Published var ctrlZoom: Bool { didSet { d.set(ctrlZoom, forKey: "ctrlZoom") } }
    @Published var terminalKeys: Bool { didSet { d.set(terminalKeys, forKey: "terminalKeys") } }
    /// True while a terminal app (TerminalKeys.bundles) is in front.
    fileprivate var terminalInFront = false
    /// The app in front when it has a built-in terminal (TerminalKeys.hosts), else nil.
    fileprivate var terminalHostPid: pid_t?

    private init() {
        d.register(defaults: ["snapOn": true, "appLanguageOn": true, "fixLayoutOn": true, "snippetsOn": true,
                              "reverseMouse": false, "ctrlZoom": true, "terminalKeys": true])
        snapOn = d.bool(forKey: "snapOn")
        snapKeys = SnapKeys(rawValue: d.string(forKey: "snapKeys") ?? "") ?? .recommended
        appLanguageOn = d.bool(forKey: "appLanguageOn")
        appLanguages = d.dictionary(forKey: "appLanguages") as? [String: String] ?? [:]
        fixLayoutOn = d.bool(forKey: "fixLayoutOn")
        snippetsOn = d.bool(forKey: "snippetsOn")
        reverseMouse = d.bool(forKey: "reverseMouse")
        ctrlZoom = d.bool(forKey: "ctrlZoom")
        terminalKeys = d.bool(forKey: "terminalKeys")
        if let data = d.data(forKey: "snippets"), let s = try? JSONDecoder().decode([Snippet].self, from: data) {
            snippets = s
        } else {
            snippets = [Snippet(trigger: ";date", text: "{date}"),
                        Snippet(trigger: ";time", text: "{time}"),
                        Snippet(trigger: ";shrug", text: "¯\\_(ツ)_/¯")]
        }
    }

    func start() {
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.didActivateApplicationNotification,
                                                          object: nil, queue: .main) { n in
            let app = n.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication
            let bundle = app?.bundleIdentifier, pid = app?.processIdentifier
            Task { @MainActor in
                KeyTools.shared.frontChanged(bundle, pid: pid)
                KeyTools.shared.appActivated(bundle)
            }
        }
        let front = NSWorkspace.shared.frontmostApplication
        frontChanged(front?.bundleIdentifier, pid: front?.processIdentifier)
        ensureTap()
    }

    // MARK: Language per app

    private var lastApp: String?
    private var switchingForApp = false

    private func frontChanged(_ bundle: String?, pid: pid_t?) {
        terminalInFront = TerminalKeys.bundles.contains(bundle ?? "")
        terminalHostPid = TerminalKeys.hosts.contains(bundle ?? "") ? pid : nil
        if let p = terminalHostPid, terminalKeys, AXIsProcessTrusted() { TerminalKeys.exposeAccessibility(pid: p) }
    }

    private func appActivated(_ bundle: String?) {
        guard let bundle, bundle != Bundle.main.bundleIdentifier else { return }
        lastApp = bundle
        guard appLanguageOn, let want = appLanguages[bundle], want != Model.shared.currentID,
              let lang = Model.shared.languages.first(where: { $0.id == want }) else { return }
        switchingForApp = true
        Model.shared.select(lang)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { Task { @MainActor in KeyTools.shared.switchingForApp = false } }
    }

    /// Called whenever the keyboard language changes: remember it for the app in front.
    func languageChanged(to id: String) {
        guard appLanguageOn, !switchingForApp, !id.isEmpty,
              let app = NSWorkspace.shared.frontmostApplication?.bundleIdentifier,
              app != Bundle.main.bundleIdentifier else { return }
        if appLanguages[app] != id { appLanguages[app] = id }
    }

    func forgetAppLanguages() { appLanguages = [:] }

    static func appName(_ bundle: String) -> String {
        guard let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: bundle) else { return bundle }
        return FileManager.default.displayName(atPath: url.path).replacingOccurrences(of: ".app", with: "")
    }

    static func deviceSymbol(_ kind: String) -> String {
        switch kind.lowercased() {
        case let k where k.contains("mouse"): "computermouse"
        case let k where k.contains("keyboard"): "keyboard"
        case let k where k.contains("trackpad"): "rectangle.and.hand.point.up.left"
        case let k where k.contains("head") || k.contains("ear"): "headphones"
        case let k where k.contains("game"): "gamecontroller"
        default: "dot.radiowaves.left.and.right"
        }
    }

    // MARK: Event tap

    fileprivate var tap: CFMachPort?
    fileprivate var typed = ""   // recent characters, for snippet triggers

    /// Starts the shared tap once Accessibility is allowed (called again every few seconds).
    func ensureTap() {
        guard tap == nil, AXIsProcessTrusted() else { return }
        let mask = CGEventMask(1 << CGEventType.keyDown.rawValue) | CGEventMask(1 << CGEventType.scrollWheel.rawValue)
            | CGEventMask(1 << CGEventType.leftMouseDown.rawValue)
        guard let t = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap, options: .defaultTap,
                                        eventsOfInterest: mask, callback: keyToolsCallback, userInfo: nil) else { return }
        tap = t
        keyToolsTap = t
        CFRunLoopAddSource(CFRunLoopGetMain(), CFMachPortCreateRunLoopSource(kCFAllocatorDefault, t, 0), .commonModes)
        CGEvent.tapEnable(tap: t, enable: true)
    }

    /// Returns true when the key press was one of our shortcuts (so it's swallowed).
    fileprivate func handleKey(code: Int64, flags: CGEventFlags, chars: String) -> Bool {
        let mods = flags.intersection([.maskCommand, .maskAlternate, .maskControl, .maskShift])

        // Window snapping
        if snapOn, mods.subtracting(.maskShift) == snapKeys.flags {
            let shift = mods.contains(.maskShift)
            switch Int(code) {
            case kVK_LeftArrow: WindowSnap.apply(shift ? .previousDisplay : .left); return true
            case kVK_RightArrow: WindowSnap.apply(shift ? .nextDisplay : .right); return true
            case kVK_UpArrow: WindowSnap.apply(shift ? .top : .maximize); return true
            case kVK_DownArrow: WindowSnap.apply(shift ? .bottom : .restore); return true
            case kVK_Return: WindowSnap.apply(.center); return true
            default: break
            }
        }

        // Fix text typed in the wrong layout: ⌥⌘T
        if fixLayoutOn, Int(code) == kVK_ANSI_T, mods == [.maskAlternate, .maskCommand] {
            LayoutFixer.fixSelection()
            return true
        }

        // Snippets: remember typed characters; expand when the end matches a trigger.
        if mods.contains(.maskCommand) || mods.contains(.maskControl) { typed = ""; return false }
        switch Int(code) {
        case kVK_Delete: typed = String(typed.dropLast()); return false
        case kVK_Return, kVK_Tab, kVK_Escape, kVK_LeftArrow, kVK_RightArrow, kVK_UpArrow, kVK_DownArrow:
            typed = ""; return false
        default: break
        }
        guard snippetsOn, !chars.isEmpty else { return false }
        typed += chars
        if typed.count > 64 { typed = String(typed.suffix(64)) }
        if let s = snippets.first(where: { !$0.trigger.isEmpty && typed.hasSuffix($0.trigger) }) {
            typed = ""
            let deleteCount = s.trigger.count - 1   // the last character hasn't been typed yet: we swallow it
            DispatchQueue.main.async { Typist.expand(deleting: deleteCount, with: Snippets.fill(s.text)) }
            return true
        }
        return false
    }

    // MARK: Ctrl + scroll zoom

    private var zoomAccum = 0.0        // trackpad points scrolled since the last zoom step
    private var lastZoom = Date.distantPast

    /// Windows-style zoom: Ctrl + wheel sends ⌘+ / ⌘− to the app in front. Returns true to swallow the scroll.
    fileprivate func handleZoomScroll(_ event: CGEvent) -> Bool {
        guard ctrlZoom else { return false }
        let mods = event.flags.intersection([.maskCommand, .maskAlternate, .maskControl, .maskShift])
        // The physical Ctrl key, whatever Mac modifier it's remapped to (often ⌘ on Windows keyboards).
        guard mods == KeyNames.ctrlKeyFlag else { return false }
        // Undo natural scrolling so "wheel away from you" is always zoom in, like on Windows.
        let inverted = NSEvent(cgEvent: event)?.isDirectionInvertedFromDevice ?? false
        let sign: Double = inverted ? -1 : 1
        let now = Date()
        var step = 0
        if event.getIntegerValueField(.scrollWheelEventIsContinuous) == 0 {
            // Mouse wheel: one step per notch; the short gap stops free-spinning wheels racing ahead.
            let delta = Double(event.getIntegerValueField(.scrollWheelEventDeltaAxis1)) * sign
            if delta != 0, now.timeIntervalSince(lastZoom) > 0.05 { step = delta > 0 ? 1 : -1 }
        } else {
            // Trackpad / Magic Mouse: ignore the coasting after the fingers lift, step every 40 points.
            if event.getIntegerValueField(.scrollWheelEventMomentumPhase) != 0 { return true }
            if event.getIntegerValueField(.scrollWheelEventScrollPhase) == 1 { zoomAccum = 0 }   // gesture began
            zoomAccum += event.getDoubleValueField(.scrollWheelEventPointDeltaAxis1) * sign
            if abs(zoomAccum) >= 40 { step = zoomAccum > 0 ? 1 : -1; zoomAccum = 0 }
        }
        if step != 0 {
            lastZoom = now
            Typist.shortcut(CGKeyCode(step > 0 ? kVK_ANSI_Equal : kVK_ANSI_Minus), flags: .maskCommand)
        }
        return true
    }
}

private var keyToolsTap: CFMachPort?

private let keyToolsCallback: CGEventTapCallBack = { _, type, event, _ in
    switch type {
    case .tapDisabledByTimeout, .tapDisabledByUserInput:
        if let t = keyToolsTap { CGEvent.tapEnable(tap: t, enable: true) }
    case .leftMouseDown:
        Task { @MainActor in KeyTools.shared.typed = "" }
    case .scrollWheel:
        if MainActor.assumeIsolated({ KeyTools.shared.handleZoomScroll(event) }) { return nil }
        // Mouse wheels send line-based (non-continuous) events; trackpads and Magic Mouse are continuous.
        if event.getIntegerValueField(.scrollWheelEventIsContinuous) == 0,
           MainActor.assumeIsolated({ KeyTools.shared.reverseMouse }) {
            for f in [CGEventField.scrollWheelEventDeltaAxis1, .scrollWheelEventDeltaAxis2,
                      .scrollWheelEventPointDeltaAxis1, .scrollWheelEventPointDeltaAxis2] {
                event.setIntegerValueField(f, value: -event.getIntegerValueField(f))
            }
            for f in [CGEventField.scrollWheelEventFixedPtDeltaAxis1, .scrollWheelEventFixedPtDeltaAxis2] {
                event.setDoubleValueField(f, value: -event.getDoubleValueField(f))
            }
        }
    case .keyDown:
        if event.getIntegerValueField(.eventSourceUserData) == Typist.marker { break }   // our own typing
        let code = event.getIntegerValueField(.keyboardEventKeycode)
        // In a terminal, the physical Ctrl key (remapped to ⌘) sends a real Control again.
        let remap = MainActor.assumeIsolated { () -> TerminalKeys.Remap? in
            let k = KeyTools.shared
            guard k.terminalKeys, k.terminalInFront || k.terminalHostPid != nil,
                  let r = TerminalKeys.remap(code: Int(code),
                                             mods: event.flags.intersection([.maskCommand, .maskAlternate, .maskControl, .maskShift]),
                                             ctrlFlag: KeyNames.ctrlKeyFlag, keepCmdShiftV: ClipHotKey.shortcut == .cmdShiftV)
            else { return nil }
            // In Claude / VS Code / Cursor, only while their terminal has focus.
            if let pid = k.terminalHostPid, !TerminalKeys.terminalFocused(pid: pid) { return nil }
            return r
        }
        if let remap {
            TerminalKeys.apply(remap, to: event)
            Task { @MainActor in KeyTools.shared.typed = "" }
            break
        }
        var len = 0
        var buf = [UniChar](repeating: 0, count: 8)
        event.keyboardGetUnicodeString(maxStringLength: 8, actualStringLength: &len, unicodeString: &buf)
        let chars = String(utf16CodeUnits: buf, count: len)
        let flags = event.flags
        let swallow = MainActor.assumeIsolated { KeyTools.shared.handleKey(code: code, flags: flags, chars: chars) }
        if swallow { return nil }
    default: break
    }
    return Unmanaged.passUnretained(event)
}

// MARK: - Typing helper

enum Typist {
    static let marker: Int64 = 0x4C53_5459   // tags events we post, so our own tap ignores them

    private static func post(_ code: CGKeyCode, flags: CGEventFlags = [], text: String? = nil) {
        let src = CGEventSource(stateID: .combinedSessionState)
        for down in [true, false] {
            guard let e = CGEvent(keyboardEventSource: src, virtualKey: code, keyDown: down) else { continue }
            e.flags = flags
            e.setIntegerValueField(.eventSourceUserData, value: marker)
            if let text {
                let u = Array(text.utf16)
                e.keyboardSetUnicodeString(stringLength: u.count, unicodeString: u)
            }
            e.post(tap: .cghidEventTap)
        }
    }

    /// Presses a keyboard shortcut, e.g. ⌘= for zoom in.
    static func shortcut(_ code: CGKeyCode, flags: CGEventFlags) { post(code, flags: flags) }

    static func backspace(_ n: Int) { for _ in 0..<max(n, 0) { post(CGKeyCode(kVK_Delete)) } }

    /// Types text directly (no clipboard), in small chunks the receiving app accepts.
    static func type(_ text: String) {
        var chunk = ""
        for ch in text {
            if ch == "\n" {
                if !chunk.isEmpty { post(0, text: chunk); chunk = "" }
                post(CGKeyCode(kVK_Return))
                continue
            }
            chunk.append(ch)
            if chunk.utf16.count >= 16 { post(0, text: chunk); chunk = "" }
        }
        if !chunk.isEmpty { post(0, text: chunk) }
    }

    static func expand(deleting n: Int, with text: String) {
        backspace(n)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.03) { type(text) }
    }

    static func command(_ key: Int) { post(CGKeyCode(key), flags: .maskCommand) }
}

enum Snippets {
    /// Fills placeholders: {date}, {time}, {clipboard}.
    static func fill(_ text: String) -> String {
        let df = DateFormatter()
        df.dateStyle = .medium
        let tf = DateFormatter()
        tf.timeStyle = .short
        return text
            .replacingOccurrences(of: "{date}", with: df.string(from: Date()))
            .replacingOccurrences(of: "{time}", with: tf.string(from: Date()))
            .replacingOccurrences(of: "{clipboard}", with: NSPasteboard.general.string(forType: .string) ?? "")
    }
}

// MARK: - Window snapping

enum SnapAction { case left, right, top, bottom, maximize, center, restore, nextDisplay, previousDisplay }

@MainActor enum WindowSnap {
    private static func focusedWindow() -> AXUIElement? {
        guard let app = NSWorkspace.shared.frontmostApplication else { return nil }
        let el = AXUIElementCreateApplication(app.processIdentifier)
        var w: CFTypeRef?
        guard AXUIElementCopyAttributeValue(el, kAXFocusedWindowAttribute as CFString, &w) == .success, let w,
              CFGetTypeID(w) == AXUIElementGetTypeID() else { return nil }
        return (w as! AXUIElement)
    }

    private static func frame(_ w: AXUIElement) -> CGRect? {
        var p: CFTypeRef?, s: CFTypeRef?
        guard AXUIElementCopyAttributeValue(w, kAXPositionAttribute as CFString, &p) == .success,
              AXUIElementCopyAttributeValue(w, kAXSizeAttribute as CFString, &s) == .success, let p, let s else { return nil }
        var pt = CGPoint.zero, sz = CGSize.zero
        AXValueGetValue(p as! AXValue, .cgPoint, &pt)
        AXValueGetValue(s as! AXValue, .cgSize, &sz)
        return CGRect(origin: pt, size: sz)
    }

    private static func set(_ w: AXUIElement, _ r: CGRect) {
        var pt = r.origin, sz = r.size
        // Size, move, size again: some apps clamp the size against the old position.
        if let s = AXValueCreate(.cgSize, &sz) { AXUIElementSetAttributeValue(w, kAXSizeAttribute as CFString, s) }
        if let p = AXValueCreate(.cgPoint, &pt) { AXUIElementSetAttributeValue(w, kAXPositionAttribute as CFString, p) }
        if let s = AXValueCreate(.cgSize, &sz) { AXUIElementSetAttributeValue(w, kAXSizeAttribute as CFString, s) }
    }

    /// Screen's usable area in Accessibility coordinates (origin at the top-left of the main screen).
    private static func axArea(_ screen: NSScreen) -> CGRect {
        let main = NSScreen.screens.first?.frame.height ?? 0
        let v = screen.visibleFrame
        return CGRect(x: v.minX, y: main - v.maxY, width: v.width, height: v.height)
    }

    private static func screen(containing r: CGRect) -> NSScreen? {
        NSScreen.screens.max { axArea($0).intersection(r).area < axArea($1).intersection(r).area }
    }

    static func apply(_ action: SnapAction) {
        guard AXIsProcessTrusted() else { ClipboardPopup.requestTrust(); return }
        guard let w = focusedWindow(), let f = frame(w), let scr = screen(containing: f) else { return }
        let a = axArea(scr)
        var target: CGRect
        switch action {
        case .left: target = CGRect(x: a.minX, y: a.minY, width: a.width / 2, height: a.height)
        case .right: target = CGRect(x: a.midX, y: a.minY, width: a.width / 2, height: a.height)
        case .top: target = CGRect(x: a.minX, y: a.minY, width: a.width, height: a.height / 2)
        case .bottom: target = CGRect(x: a.minX, y: a.midY, width: a.width, height: a.height / 2)
        case .maximize: target = a
        case .center:
            let sz = CGSize(width: min(f.width, a.width * 0.8), height: min(f.height, a.height * 0.85))
            target = CGRect(x: a.midX - sz.width / 2, y: a.midY - sz.height / 2, width: sz.width, height: sz.height)
        case .restore:
            // Back to the size it had before the last snap; otherwise a comfortable centred size.
            if let p = previousFor(f) {
                target = p
            } else {
                let sz = CGSize(width: a.width * 0.6, height: a.height * 0.7)
                target = CGRect(x: a.midX - sz.width / 2, y: a.midY - sz.height / 2, width: sz.width, height: sz.height)
            }
        case .nextDisplay, .previousDisplay:
            let screens = NSScreen.screens.sorted { $0.frame.minX < $1.frame.minX }
            guard screens.count > 1, let i = screens.firstIndex(of: scr) else { return }
            let next = screens[(i + (action == .nextDisplay ? 1 : screens.count - 1)) % screens.count]
            let b = axArea(next)
            // Keep the same relative position and size on the other display.
            let rx = (f.minX - a.minX) / a.width, ry = (f.minY - a.minY) / a.height
            let rw = min(f.width / a.width, 1), rh = min(f.height / a.height, 1)
            target = CGRect(x: b.minX + rx * b.width, y: b.minY + ry * b.height, width: rw * b.width, height: rh * b.height)
        }
        if action != .restore {
            // Snapping again from a snapped spot keeps the size from before the first snap.
            let original = previousFor(f) ?? f
            lastSnapped = (target, original)
        }
        set(w, target)
    }

    private static var lastSnapped: (snapped: CGRect, original: CGRect)?
    private static func previousFor(_ current: CGRect) -> CGRect? {
        guard let l = lastSnapped, abs(l.snapped.minX - current.minX) < 30, abs(l.snapped.minY - current.minY) < 30 else { return nil }
        lastSnapped = nil
        return l.original
    }
}

private extension CGRect {
    var area: CGFloat { isNull ? 0 : width * height }
}

// MARK: - Wrong-layout fixer

@MainActor enum LayoutFixer {
    /// Character produced by each key (plain and with Shift) on a keyboard layout.
    private static func keyMap(_ source: TISInputSource) -> [Character: (UInt16, Bool)]? {
        guard let ptr = TISGetInputSourceProperty(source, kTISPropertyUnicodeKeyLayoutData) else { return nil }
        let data = Unmanaged<CFData>.fromOpaque(ptr).takeUnretainedValue() as Data
        var map: [Character: (UInt16, Bool)] = [:]
        data.withUnsafeBytes { raw in
            guard let layout = raw.baseAddress?.assumingMemoryBound(to: UCKeyboardLayout.self) else { return }
            for shift in [false, true] {
                for code in UInt16(0)..<UInt16(51) {
                    var dead: UInt32 = 0
                    var len = 0
                    var chars = [UniChar](repeating: 0, count: 4)
                    let mods = UInt32(shift ? (shiftKey >> 8) & 0xFF : 0)
                    UCKeyTranslate(layout, code, UInt16(kUCKeyActionDown), mods, UInt32(LMGetKbdType()),
                                   OptionBits(kUCKeyTranslateNoDeadKeysMask), &dead, 4, &len, &chars)
                    guard len > 0 else { continue }
                    let s = String(utf16CodeUnits: chars, count: len)
                    if s.count == 1, let c = s.first, map[c] == nil, !c.isWhitespace { map[c] = (code, shift) }
                }
            }
        }
        return map
    }

    private static func char(_ map: [Character: (UInt16, Bool)], key: (UInt16, Bool)) -> Character? {
        map.first { $0.value == key }?.key
    }

    /// Converts text between the two layouts it most likely came from / was meant for.
    static func convert(_ text: String) -> (String, InputLang)? {
        let langs = Model.shared.languages.compactMap { l -> (InputLang, [Character: (UInt16, Bool)])? in
            keyMap(l.source).map { (l, $0) }
        }
        guard langs.count >= 2 else { return nil }
        // Source layout: the one whose own characters cover the most of the text (shared ones don't count).
        func score(_ m: [Character: (UInt16, Bool)]) -> Int {
            text.filter { c in m[c] != nil && !langs.allSatisfy { $0.1[c] != nil } }.count
        }
        let from = langs.max { score($0.1) < score($1.1) }!
        // Target: the current language if it differs, else the next one in the list.
        let to = langs.first { $0.0.id == Model.shared.currentID && $0.0.id != from.0.id }
            ?? langs.first { $0.0.id != from.0.id }!
        var out = ""
        for c in text {
            if let key = from.1[c], let t = char(to.1, key: key) { out.append(t) } else { out.append(c) }
        }
        return (out, to.0)
    }

    /// Copies the selected text, converts it and pastes it back, then switches to the right language.
    static func fixSelection() {
        let pb = NSPasteboard.general
        let saved = pb.pasteboardItems?.compactMap { item -> NSPasteboardItem? in
            let copy = NSPasteboardItem()
            for t in item.types { if let d = item.data(forType: t) { copy.setData(d, forType: t) } }
            return copy
        } ?? []
        let before = pb.changeCount
        Tools.shared.suppressClipboard(for: 1.5)
        Typist.command(kVK_ANSI_C)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.2) {
            guard pb.changeCount != before, let text = pb.string(forType: .string), !text.isEmpty else {
                HUD.shared.show(short: "⌨︎", name: "Select the text first")
                return
            }
            guard let (fixed, lang) = convert(text) else {
                HUD.shared.show(short: "⌨︎", name: "Needs two keyboard layouts")
                return
            }
            pb.clearContents()
            pb.setString(fixed, forType: .string)
            Typist.command(kVK_ANSI_V)
            Model.shared.select(lang, popup: true)
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.4) {
                pb.clearContents()
                if !saved.isEmpty { pb.writeObjects(saved) }
            }
        }
    }
}
