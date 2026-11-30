// Perch — a menu bar toolbox: keyboard language switching, system stats, clipboard history,
// window snapping, display and audio controls, and many small everyday tools.

import Cocoa
import Carbon
import SwiftUI
import Combine
import ServiceManagement

// MARK: - Shortcut modes

enum Mod: Hashable { case ctrl, opt, cmd, shift }

enum ShortcutMode: String, CaseIterable, Identifiable {
    case ctrlAlt = "Ctrl + Alt"
    case altShift = "Alt + Shift"
    case ctrlShift = "Ctrl + Shift"
    var id: String { rawValue }

    // Command is accepted in place of Ctrl or Alt, so it works whatever modifier-key swaps you made.
    func matches(_ m: Set<Mod>) -> Bool {
        guard m.count == 2 else { return false }
        switch self {
        case .ctrlAlt:   return !m.contains(.shift)
        case .altShift:  return m.contains(.shift) && (m.contains(.opt) || m.contains(.cmd))
        case .ctrlShift: return m.contains(.shift) && (m.contains(.ctrl) || m.contains(.cmd))
        }
    }
}

// MARK: - Keyboard languages

struct InputLang: Identifiable {
    let id: String
    let name: String
    let short: String
    let language: String   // e.g. "Arabic"
    let source: TISInputSource
}

func tisProp<T>(_ s: TISInputSource, _ key: CFString) -> T? {
    guard let p = TISGetInputSourceProperty(s, key) else { return nil }
    return Unmanaged<AnyObject>.fromOpaque(p).takeUnretainedValue() as? T
}

private func tisList(_ filter: [String: Any], all: Bool) -> [TISInputSource] {
    guard let cf = TISCreateInputSourceList(filter as CFDictionary, all)?.takeRetainedValue(),
          let list = cf as? [TISInputSource] else { return [] }
    return list
}

private func isOn(_ s: TISInputSource) -> Bool {
    (tisProp(s, kTISPropertyInputSourceIsEnabled) as NSNumber?)?.boolValue ?? false
}

/// The input method an input mode belongs to (e.g. "Japanese – Romaji" for its "Hiragana" mode).
func parentMethod(of s: TISInputSource) -> TISInputSource? {
    guard (tisProp(s, kTISPropertyInputSourceType) as String?) == kTISTypeKeyboardInputMode as String,
          let bundle: String = tisProp(s, kTISPropertyBundleID) else { return nil }
    return tisList([kTISPropertyBundleID as String: bundle,
                    kTISPropertyInputSourceType as String: kTISTypeKeyboardInputMethodModeEnabled as String], all: true).first
}

/// macOS reports an input mode as "enabled" even when its input method is switched off, so the
/// mode is not really in the input menu. Only count it when its input method is on too.
private func reallyEnabled(_ s: TISInputSource) -> Bool {
    guard isOn(s) else { return false }
    if let parent = parentMethod(of: s) { return isOn(parent) }
    return true
}

private func makeLang(_ s: TISInputSource) -> InputLang {
    let id: String = tisProp(s, kTISPropertyInputSourceID) ?? ""
    let name: String = tisProp(s, kTISPropertyLocalizedName) ?? id
    let langs: [String] = tisProp(s, kTISPropertyInputSourceLanguages) ?? []
    let short = String((langs.first ?? name).prefix(2)).uppercased()
    var language = langs.first.flatMap { Locale.current.localizedString(forIdentifier: $0) } ?? ""
    if let parent = parentMethod(of: s), let pname: String = tisProp(parent, kTISPropertyLocalizedName), pname != name {
        language = pname   // e.g. "Japanese – Romaji", tells the two "Hiragana" modes apart
    }
    return InputLang(id: id, name: name, short: short, language: language, source: s)
}

func enabledLanguages() -> [InputLang] {
    tisList([kTISPropertyInputSourceCategory as String: kTISCategoryKeyboardInputSource as String,
             kTISPropertyInputSourceIsSelectCapable as String: true], all: false)
        .filter(reallyEnabled)
        .map(makeLang)
}

/// Every keyboard layout / input mode installed on this Mac that can be turned on but isn't yet.
func addableLanguages() -> [InputLang] {
    let list = tisList([kTISPropertyInputSourceCategory as String: kTISCategoryKeyboardInputSource as String,
                        kTISPropertyInputSourceIsEnableCapable as String: true,
                        kTISPropertyInputSourceIsSelectCapable as String: true], all: true)
    let enabled = Set(enabledLanguages().map(\.id))
    let types: Set<String> = [kTISTypeKeyboardLayout as String, kTISTypeKeyboardInputMode as String,
                              kTISTypeKeyboardInputMethodWithoutModes as String]
    var seen = Set<String>()
    return list.compactMap { s -> InputLang? in
        let type: String = tisProp(s, kTISPropertyInputSourceType) ?? ""
        guard types.contains(type), !reallyEnabled(s) else { return nil }
        let l = makeLang(s)
        guard !enabled.contains(l.id), seen.insert(l.id).inserted else { return nil }
        return l
    }
    .sorted { ($0.name.lowercased(), $0.language.lowercased()) < ($1.name.lowercased(), $1.language.lowercased()) }
}

func currentLanguageID() -> String {
    tisProp(TISCopyCurrentKeyboardInputSource().takeRetainedValue(), kTISPropertyInputSourceID) ?? ""
}

// MARK: - Global key listener (event tap)

var tapEnabled = true
var tapMode: ShortcutMode = .ctrlAlt
var peak = Set<Mod>()
var spoiled = false
var comboStart = Date()
var eventTap: CFMachPort?

func modsOf(_ f: CGEventFlags) -> Set<Mod> {
    var s = Set<Mod>()
    if f.contains(.maskControl) { s.insert(.ctrl) }
    if f.contains(.maskAlternate) { s.insert(.opt) }
    if f.contains(.maskCommand) { s.insert(.cmd) }
    if f.contains(.maskShift) { s.insert(.shift) }
    return s
}

let tapCallback: CGEventTapCallBack = { _, type, event, _ in
    if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
        if let t = eventTap { CGEvent.tapEnable(tap: t, enable: true) }
        return Unmanaged.passUnretained(event)
    }
    if type == .flagsChanged {
        let now = modsOf(event.flags)
        if now.isEmpty {
            if !peak.isEmpty && !spoiled && tapEnabled
                && Date().timeIntervalSince(comboStart) < 1.0 && tapMode.matches(peak) {
                Task { @MainActor in Model.shared.switchNext() }
            }
            peak = []
            spoiled = false
        } else {
            if peak.isEmpty { comboStart = Date() }
            peak.formUnion(now)
        }
    } else if !peak.isEmpty {
        spoiled = true   // a real shortcut (modifier + key/click) — don't switch
    }
    return Unmanaged.passUnretained(event)
}

func startTap() {
    guard eventTap == nil else { return }
    let mask: CGEventMask =
        (1 << CGEventType.flagsChanged.rawValue) | (1 << CGEventType.keyDown.rawValue) |
        (1 << CGEventType.leftMouseDown.rawValue) | (1 << CGEventType.rightMouseDown.rawValue) |
        (1 << CGEventType.otherMouseDown.rawValue) | (1 << CGEventType.scrollWheel.rawValue)
    guard let t = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap,
                                    options: .listenOnly, eventsOfInterest: mask,
                                    callback: tapCallback, userInfo: nil) else { return }
    eventTap = t
    CFRunLoopAddSource(CFRunLoopGetMain(), CFMachPortCreateRunLoopSource(kCFAllocatorDefault, t, 0), .commonModes)
    CGEvent.tapEnable(tap: t, enable: true)
}

// MARK: - App state

@MainActor final class Model: ObservableObject {
    static let shared = Model()
    var onChange: (@MainActor () -> Void)?

    @Published var enabled: Bool {
        didSet { UserDefaults.standard.set(enabled, forKey: "enabled"); tapEnabled = enabled; onChange?() }
    }
    @Published var mode: ShortcutMode {
        didSet { UserDefaults.standard.set(mode.rawValue, forKey: "mode"); tapMode = mode }
    }
    @Published var showHUD: Bool {
        didSet { UserDefaults.standard.set(showHUD, forKey: "showHUD") }
    }
    @Published var launchAtLogin: Bool {
        didSet {
            do {
                if launchAtLogin { try SMAppService.mainApp.register() }
                else { try SMAppService.mainApp.unregister() }
            } catch { NSLog("Perch login item: \(error)") }
        }
    }
    @Published var permission = false
    @Published var languages: [InputLang] = []
    @Published var currentID = ""

    private init() {
        let d = UserDefaults.standard
        d.register(defaults: ["enabled": true, "mode": ShortcutMode.ctrlAlt.rawValue, "showHUD": true])
        enabled = d.bool(forKey: "enabled")
        mode = ShortcutMode(rawValue: d.string(forKey: "mode") ?? "") ?? .ctrlAlt
        showHUD = d.bool(forKey: "showHUD")
        launchAtLogin = SMAppService.mainApp.status == .enabled
        tapEnabled = enabled
        tapMode = mode
    }

    var current: InputLang? { languages.first { $0.id == currentID } }

    func refresh() {
        languages = enabledLanguages()
        currentID = currentLanguageID()
        onChange?()
    }

    func switchNext() {
        refresh()
        guard languages.count > 1 else { return }
        let i = languages.firstIndex { $0.id == currentID } ?? -1
        select(languages[(i + 1) % languages.count], popup: showHUD)
    }

    func select(_ l: InputLang, popup: Bool = false) {
        TISSelectInputSource(l.source)
        currentID = l.id
        onChange?()
        if popup { HUD.shared.show(short: l.short, name: l.name) }
    }

    func openPermissionSettings() {
        NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ListenEvent")!)
    }

    var onManageLanguages: (() -> Void)?
    var onEditSnippets: (() -> Void)?
    func manageLanguages() { onManageLanguages?() }

    /// Turns on exactly the language picked. For an input mode (e.g. Japanese "Hiragana") its input
    /// method is switched on too, and any other modes macOS switches on alongside it are turned off again.
    func addLanguage(_ l: InputLang) {
        let before = Set(enabledLanguages().map(\.id))
        if let parent = parentMethod(of: l.source), !isOn(parent) { TISEnableInputSource(parent) }
        TISEnableInputSource(l.source)
        let bundle: String? = tisProp(l.source, kTISPropertyBundleID)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.4) { [self] in
            for extra in enabledLanguages() where !before.contains(extra.id) && extra.id != l.id
                && (tisProp(extra.source, kTISPropertyBundleID) as String?) == bundle {
                TISDisableInputSource(extra.source)
            }
            refreshSoon()
        }
        refresh()
    }

    func removeLanguage(_ l: InputLang) {
        guard languages.count > 1 else { return }
        if l.id == currentID, let other = languages.first(where: { $0.id != l.id }) { select(other) }
        if let parent = parentMethod(of: l.source) {
            // Last mode of its input method: switch the whole input method off, otherwise just this mode.
            let parentID: String? = tisProp(parent, kTISPropertyInputSourceID)
            let siblings = languages.filter { other in
                other.id != l.id && parentMethod(of: other.source).flatMap { tisProp($0, kTISPropertyInputSourceID) as String? } == parentID
            }
            if siblings.isEmpty { TISDisableInputSource(parent) }
            TISDisableInputSource(l.source)
        } else {
            TISDisableInputSource(l.source)
        }
        refresh()
        refreshSoon()
    }

    /// macOS applies input source changes a moment later; read them again once it has.
    func refreshSoon() {
        for delay in [0.3, 1.0] {
            DispatchQueue.main.asyncAfter(deadline: .now() + delay) { Model.shared.refresh() }
        }
    }

    func openKeyboardSettings() {
        NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.Keyboard-Settings.extension")!)
    }
}

// MARK: - Language popup (HUD)

struct HUDView: View {
    let short: String
    let name: String
    var body: some View {
        VStack(spacing: 6) {
            Text(short).font(.system(size: 44, weight: .bold, design: .rounded))
            Text(name).font(.system(size: 14, weight: .medium))
        }
        .foregroundStyle(Color.white)
        .padding(.horizontal, 36).padding(.vertical, 22)
        .background(RoundedRectangle(cornerRadius: 20).fill(Color.black.opacity(0.75)))
    }
}

@MainActor final class HUD: NSObject {
    static let shared = HUD()
    private lazy var panel: NSPanel = {
        let p = NSPanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel],
                        backing: .buffered, defer: false)
        p.isOpaque = false
        p.backgroundColor = .clear
        p.hasShadow = false
        p.level = .statusBar
        p.ignoresMouseEvents = true
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        return p
    }()

    func show(short: String, name: String) {
        NSObject.cancelPreviousPerformRequests(withTarget: self)
        let host = NSHostingView(rootView: HUDView(short: short, name: name))
        let size = host.fittingSize
        panel.contentView = host
        if let f = (NSScreen.main ?? NSScreen.screens.first)?.visibleFrame {
            panel.setFrame(NSRect(x: f.midX - size.width / 2, y: f.minY + f.height * 0.2,
                                  width: size.width, height: size.height), display: true)
        }
        panel.alphaValue = 1
        panel.orderFrontRegardless()
        perform(#selector(fadeOut), with: nil, afterDelay: 0.7)
    }

    @objc private func fadeOut() {
        NSAnimationContext.runAnimationGroup { ctx in
            ctx.duration = 0.25
            panel.animator().alphaValue = 0
        }
        perform(#selector(hide), with: nil, afterDelay: 0.3)
    }

    @objc private func hide() { panel.orderOut(nil) }
}

// MARK: - Settings window

struct SettingsView: View {
    @ObservedObject var m: Model
    @ObservedObject var d = Dashboard.shared
    @ObservedObject var tools = Tools.shared
    @State private var accessibilityOK = ClipboardPopup.trusted
    private let permissionTimer = Timer.publish(every: 2, on: .main, in: .common).autoconnect()

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack(spacing: 12) {
                Image(systemName: "globe").font(.system(size: 34)).foregroundStyle(Color.accentColor)
                VStack(alignment: .leading, spacing: 2) {
                    Text("Perch").font(.title2).bold()
                    Text("Your Mac's toolbox in the menu bar").foregroundStyle(.secondary)
                }
            }

            if !m.permission {
                HStack(spacing: 10) {
                    Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(Color.orange)
                    VStack(alignment: .leading, spacing: 2) {
                        Text("Permission needed").bold()
                        Text("Turn on Perch in Input Monitoring so it can see your shortcut. If asked, choose “Quit & Reopen”.")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                    Spacer()
                    Button("Open Settings") { m.openPermissionSettings() }
                }
                .padding(10)
                .background(RoundedRectangle(cornerRadius: 8).fill(Color.orange.opacity(0.12)))
            }

            GroupBox {
                VStack(alignment: .leading, spacing: 12) {
                    Toggle("Enabled", isOn: $m.enabled)
                    HStack {
                        Text("Shortcut")
                        Spacer()
                        Picker("", selection: $m.mode) {
                            ForEach(ShortcutMode.allCases) { Text($0.rawValue).tag($0) }
                        }
                        .pickerStyle(.segmented).labelsHidden().frame(width: 270)
                    }
                    Toggle("Show language popup when switching", isOn: $m.showHUD)
                    Toggle("Start at login", isOn: $m.launchAtLogin)
                }
                .padding(6)
            }

            GroupBox("Your languages") {
                VStack(alignment: .leading, spacing: 6) {
                    ForEach(m.languages) { lang in
                        let on = lang.id == m.currentID
                        Button { m.select(lang) } label: {
                            HStack {
                                Text(lang.short)
                                    .font(.system(size: 11, weight: .bold, design: .rounded))
                                    .frame(width: 30, height: 20)
                                    .background(RoundedRectangle(cornerRadius: 4)
                                        .fill(on ? Color.accentColor : Color.gray.opacity(0.2)))
                                    .foregroundStyle(on ? Color.white : Color.primary)
                                Text(lang.name)
                                Spacer()
                                if on { Image(systemName: "checkmark").foregroundStyle(Color.accentColor) }
                            }
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                    }
                    Button("Add or remove languages…") { m.manageLanguages() }
                        .buttonStyle(.link).padding(.top, 4)
                }
                .padding(6)
                .frame(maxWidth: .infinity, alignment: .leading)
            }

            GroupBox("Tools") {
                VStack(alignment: .leading, spacing: 10) {
                    HStack {
                        Text("Reduce White Point strength")
                        Slider(value: $d.whitePointStrength, in: 0.1...0.6)
                        Text("\(Int(d.whitePointStrength * 100))%").monospacedDigit().frame(width: 40, alignment: .trailing)
                    }
                }
                .padding(6)
            }

            GroupBox("Clipboard History") {
                VStack(alignment: .leading, spacing: 10) {
                    Toggle("Keep clipboard history (text and images; passwords from password managers are skipped)", isOn: $tools.clipboardOn)
                    Group {
                        HStack {
                            Text("Open history with")
                            Spacer()
                            Picker("", selection: $tools.clipShortcut) {
                                ForEach(ClipShortcut.allCases) { s in
                                    Text(s == .off ? "Off" : "\(s.label)   (\(s.windowsLabel))").tag(s)
                                }
                            }
                            .labelsHidden().frame(width: 230)
                        }
                        Toggle("Remember history after restarting the Mac", isOn: $tools.clipRemember)
                        Toggle("Add screenshots too (⇧⌘3 / ⇧⌘4 files and ⌃⇧⌘4 copies)", isOn: $tools.clipScreenshots)
                        Toggle("Type the picked item into the app you're using (needs Accessibility)", isOn: $tools.clipAutoPaste)
                        if (tools.clipAutoPaste || tools.clipShortcut == .optV) && !accessibilityOK {
                            HStack(spacing: 8) {
                                Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(Color.orange)
                                Text("Allow Perch in Accessibility so \(tools.clipShortcut.windowsLabel) opens the list (instead of typing √) and the item is typed into your app.").font(.caption).fixedSize(horizontal: false, vertical: true)
                                Spacer()
                                Button("Allow…") { ClipboardPopup.requestTrust() }
                            }
                        }
                        HStack {
                            Text("Items to keep")
                            Spacer()
                            Picker("", selection: $tools.clipLimit) {
                                ForEach([25, 50, 100, 200], id: \.self) { Text("\($0)").tag($0) }
                            }
                            .pickerStyle(.segmented).labelsHidden().frame(width: 200)
                        }
                    }
                    .disabled(!tools.clipboardOn)
                }
                .padding(6)
            }

            HStack {
                Text("Tip: press both keys together, then let go.")
                    .font(.caption).foregroundStyle(.secondary)
                Spacer()
                Button("Quit Perch") { NSApp.terminate(nil) }
            }
        }
        .padding(20)
        .frame(width: 480)
        .onReceive(permissionTimer) { _ in accessibilityOK = ClipboardPopup.trusted }
    }
}

// MARK: - Add / remove languages window

struct LanguagesView: View {
    @ObservedObject var m: Model
    @State private var query = ""
    @State private var addable: [InputLang] = []

    private var filtered: [InputLang] {
        let q = query.trimmingCharacters(in: .whitespaces)
        guard !q.isEmpty else { return addable }
        return addable.filter { $0.name.localizedCaseInsensitiveContains(q) || $0.language.localizedCaseInsensitiveContains(q) }
    }

    private func row(_ l: InputLang, on: Bool) -> some View {
        HStack(spacing: 10) {
            Text(l.short)
                .font(.system(size: 11, weight: .bold, design: .rounded))
                .frame(width: 30, height: 20)
                .background(RoundedRectangle(cornerRadius: 4).fill(on ? Color.accentColor : Color.gray.opacity(0.2)))
                .foregroundStyle(on ? Color.white : Color.primary)
            VStack(alignment: .leading, spacing: 1) {
                Text(l.name)
                if !l.language.isEmpty && l.language != l.name {
                    Text(l.language).font(.caption).foregroundStyle(.secondary)
                }
            }
            Spacer()
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Your languages").font(.headline)
            VStack(spacing: 6) {
                ForEach(m.languages) { l in
                    HStack {
                        row(l, on: l.id == m.currentID)
                        Button { m.removeLanguage(l); reload() } label: {
                            Image(systemName: "minus.circle.fill").foregroundStyle(Color.red)
                        }
                        .buttonStyle(.plain)
                        .disabled(m.languages.count <= 1)
                        .help(m.languages.count <= 1 ? "Keep at least one language" : "Remove \(l.name)")
                    }
                }
            }
            .padding(10)
            .background(RoundedRectangle(cornerRadius: 8).fill(Color.primary.opacity(0.05)))

            Text("Add a language").font(.headline).padding(.top, 4)
            TextField("Search languages (e.g. Arabic, Kurdish, French)", text: $query)
                .textFieldStyle(.roundedBorder)
            List(filtered) { l in
                HStack {
                    row(l, on: false)
                    Button { m.addLanguage(l); reload() } label: {
                        Image(systemName: "plus.circle.fill").foregroundStyle(Color.green)
                    }
                    .buttonStyle(.plain)
                    .help("Add \(l.name)")
                }
            }
            .frame(minHeight: 260)
            HStack {
                Text("\(addable.count) more available on this Mac").font(.caption).foregroundStyle(.secondary)
                Spacer()
                Button("Open Keyboard Settings…") { m.openKeyboardSettings() }.buttonStyle(.link)
            }
        }
        .padding(20)
        .frame(width: 440, height: 600)
        .onAppear(perform: reload)
        .onChange(of: m.languages.map(\.id)) { _ in reload() }
    }

    private func reload() { addable = addableLanguages() }
}

// MARK: - Snippets editor

struct SnippetsView: View {
    @ObservedObject var keys = KeyTools.shared

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Text Snippets").font(.headline)
            Text("Type the code anywhere and it's replaced with the text. You can use {date}, {time} and {clipboard} in the text.")
                .font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            ScrollView {
                VStack(spacing: 8) {
                    ForEach($keys.snippets) { $sn in
                        HStack(alignment: .top, spacing: 8) {
                            TextField("Code, e.g. ;mail", text: $sn.trigger)
                                .textFieldStyle(.roundedBorder).frame(width: 120)
                                .font(.system(.body, design: .monospaced))
                            TextEditor(text: $sn.text)
                                .font(.system(size: 12))
                                .frame(minHeight: 44, maxHeight: 90)
                                .overlay(RoundedRectangle(cornerRadius: 5).stroke(Color.secondary.opacity(0.3)))
                            Button { keys.snippets.removeAll { $0.id == sn.id } } label: {
                                Image(systemName: "minus.circle.fill").foregroundStyle(Color.red)
                            }
                            .buttonStyle(.plain).padding(.top, 4)
                        }
                    }
                }
                .padding(2)
            }
            HStack {
                Button {
                    keys.snippets.append(Snippet(trigger: ";", text: ""))
                } label: { Label("Add snippet", systemImage: "plus") }
                Spacer()
                Toggle("Snippets on", isOn: $keys.snippetsOn).toggleStyle(.switch)
            }
            Text("Tip: start codes with ; or another character you rarely type, so they don't trigger by accident.")
                .font(.caption).foregroundStyle(.secondary)
        }
        .padding(20)
        .frame(width: 520, height: 460)
    }
}

// MARK: - Dashboard panel (a popover-style window that always stays inside the screen)

final class DashboardPanel: NSPanel {
    static let width: CGFloat = 410
    static let preferredHeight: CGFloat = 700
    var onClose: (() -> Void)?
    private let effect = NSVisualEffectView()
    private var monitors: [Any] = []

    init() {
        super.init(contentRect: NSRect(x: 0, y: 0, width: Self.width, height: Self.preferredHeight),
                   styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        isOpaque = false
        backgroundColor = .clear
        hasShadow = true
        level = .popUpMenu
        isReleasedWhenClosed = false
        hidesOnDeactivate = false
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient]
        effect.material = .popover
        effect.state = .active
        effect.blendingMode = .behindWindow
        effect.maskImage = Self.roundedMask(radius: 12)
        contentView = effect
    }

    override var canBecomeKey: Bool { true }

    func setContent<V: View>(_ view: V) {
        let host = NSHostingView(rootView: view)
        host.translatesAutoresizingMaskIntoConstraints = false
        effect.subviews.forEach { $0.removeFromSuperview() }
        effect.addSubview(host)
        NSLayoutConstraint.activate([
            host.leadingAnchor.constraint(equalTo: effect.leadingAnchor),
            host.trailingAnchor.constraint(equalTo: effect.trailingAnchor),
            host.topAnchor.constraint(equalTo: effect.topAnchor),
            host.bottomAnchor.constraint(equalTo: effect.bottomAnchor),
        ])
    }

    /// Places the panel just under the menu bar of the screen that was clicked, centred on the
    /// icon but clamped so every edge stays visible, and shrinks it on short screens.
    func show(below button: NSStatusBarButton) {
        let mouse = NSEvent.mouseLocation
        let screen = NSScreen.screens.first { NSMouseInRect(mouse, $0.frame, false) }
            ?? button.window?.screen ?? NSScreen.main
        guard let area = screen?.visibleFrame else { return }
        var anchorX = mouse.x
        if let w = button.window {
            let r = w.convertToScreen(button.convert(button.bounds, to: nil))
            if r.midX >= area.minX && r.midX <= area.maxX { anchorX = r.midX }
        }
        let margin: CGFloat = 6
        let height = min(Self.preferredHeight, area.height - margin * 2)
        let x = min(max(anchorX - Self.width / 2, area.minX + margin), area.maxX - Self.width - margin)
        let y = area.maxY - margin - height
        setFrame(NSRect(x: x, y: y, width: Self.width, height: height), display: true)
        invalidateShadow()
        NSApp.activate(ignoringOtherApps: true)
        makeKeyAndOrderFront(nil)
        startMonitors()
    }

    override func performClose(_ sender: Any?) { close() }

    override func close() {
        guard isVisible else { return }
        monitors.forEach { NSEvent.removeMonitor($0) }
        monitors = []
        orderOut(nil)
        onClose?()
    }

    private func startMonitors() {
        guard monitors.isEmpty else { return }
        // Clicks in other apps or on the desktop close the panel, like a popover.
        if let m = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown], handler: { [weak self] _ in
            self?.close()
        }) { monitors.append(m) }
        if let m = NSEvent.addLocalMonitorForEvents(matching: [.keyDown], handler: { [weak self] e in
            if e.keyCode == 53 { self?.close(); return nil }   // Esc
            return e
        }) { monitors.append(m) }
    }

    private static func roundedMask(radius: CGFloat) -> NSImage {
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
}

// MARK: - App delegate (menu bar icon, dashboard panel, right-click menu)

@MainActor final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    let model = Model.shared
    let dashboard = Dashboard.shared
    var statusItem: NSStatusItem!
    var window: NSWindow?
    let popover = DashboardPanel()
    let menu = NSMenu()
    var outsideClick: Any?

    func applicationDidFinishLaunching(_ n: Notification) {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        if let button = statusItem.button {
            button.target = self
            button.action = #selector(statusClicked(_:))
            button.sendAction(on: [.leftMouseUp, .rightMouseUp])
            button.imagePosition = .imageLeading
        }
        menu.delegate = self

        popover.setContent(DashboardView(
            d: dashboard, lang: model, openSettings: { [weak self] in self?.showSettings() }))
        popover.onClose = { Dashboard.shared.visible = false }
        model.onManageLanguages = { [weak self] in self?.showLanguages() }
        model.onEditSnippets = { [weak self] in self?.showSnippets() }
        Tools.shared.start()
        KeyTools.shared.start()

        model.onChange = { [weak self] in self?.updateTitle() }
        model.refresh()

        let dnc = DistributedNotificationCenter.default()
        let names: [String] = [kTISNotifySelectedKeyboardInputSourceChanged as String,
                               kTISNotifyEnabledKeyboardInputSourcesChanged as String]
        for name in names {
            dnc.addObserver(self, selector: #selector(inputChanged),
                            name: Notification.Name(name), object: nil,
                            suspensionBehavior: .deliverImmediately)
        }

        model.permission = CGPreflightListenEventAccess()
        if !model.permission { CGRequestListenEventAccess() }
        startTap()
        Timer.scheduledTimer(timeInterval: 2, target: self, selector: #selector(tick), userInfo: nil, repeats: true)
        dashboard.start()

        let d = UserDefaults.standard
        if !d.bool(forKey: "launchedBefore") {
            d.set(true, forKey: "launchedBefore")
            model.launchAtLogin = true
            showSettings()
        } else if !model.permission {
            showSettings()
        } else if !launchedAsLoginItem {
            // Opened from Apps, Spotlight or Finder: show the dashboard so something visibly happens.
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.3) { self.showPopover() }
        }
    }

    private var launchedAsLoginItem: Bool {
        guard let e = NSAppleEventManager.shared().currentAppleEvent else { return false }
        return e.eventID == kAEOpenApplication &&
            e.paramDescriptor(forKeyword: keyAEPropData)?.enumCodeValue == keyAELaunchedAsLogInItem
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows: Bool) -> Bool {
        showPopover()
        return true
    }

    @objc func inputChanged() {
        model.refresh()
        KeyTools.shared.languageChanged(to: model.currentID)
    }

    @objc func tick() {
        let p = CGPreflightListenEventAccess()
        if p != model.permission { model.permission = p }
        if eventTap == nil { startTap() }
        ClipHotKey.ensureTap()
        KeyTools.shared.ensureTap()
    }

    func updateTitle() {
        guard let button = statusItem?.button else { return }
        button.title = model.current?.short ?? "⌨︎"
        button.appearsDisabled = !model.enabled
    }

    // Popover

    @objc func statusClicked(_ sender: NSStatusBarButton) {
        let event = NSApp.currentEvent
        if event?.type == .rightMouseUp || event?.modifierFlags.contains(.control) == true {
            popover.performClose(nil)
            statusItem.menu = menu
            sender.performClick(nil)
            statusItem.menu = nil
        } else if popover.isVisible {
            popover.performClose(nil)
        } else {
            showPopover()
        }
    }

    func applicationDidResignActive(_ n: Notification) { popover.close() }

    func showPopover() {
        guard let button = statusItem.button else { return }
        model.refresh()
        Tools.shared.refresh()
        Extras.shared.refreshNetwork()
        Extras.shared.refreshDevices()
        dashboard.visible = true
        NSApp.activate(ignoringOtherApps: true)
        popover.show(below: button)
    }

    // Right-click menu
    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        model.refresh()

        let dash = NSMenuItem(title: "Open Dashboard", action: #selector(openDashboard), keyEquivalent: "")
        dash.target = self
        menu.addItem(dash)
        menu.addItem(.separator())

        for lang in model.languages {
            let item = NSMenuItem(title: "\(lang.short)   \(lang.name)", action: #selector(pickLanguage(_:)), keyEquivalent: "")
            item.target = self
            item.representedObject = lang.id
            item.state = lang.id == model.currentID ? .on : .off
            menu.addItem(item)
        }
        menu.addItem(.separator())

        let enabled = NSMenuItem(title: "Enabled", action: #selector(toggleEnabled), keyEquivalent: "")
        enabled.target = self
        enabled.state = model.enabled ? .on : .off
        menu.addItem(enabled)

        let shortcutItem = NSMenuItem(title: "Shortcut", action: nil, keyEquivalent: "")
        let sub = NSMenu()
        for mode in ShortcutMode.allCases {
            let i = NSMenuItem(title: mode.rawValue, action: #selector(pickMode(_:)), keyEquivalent: "")
            i.target = self
            i.representedObject = mode.rawValue
            i.state = mode == model.mode ? .on : .off
            sub.addItem(i)
        }
        shortcutItem.submenu = sub
        menu.addItem(shortcutItem)

        if !model.permission {
            let warn = NSMenuItem(title: "⚠️ Allow Input Monitoring…", action: #selector(openPermission), keyEquivalent: "")
            warn.target = self
            menu.addItem(warn)
        }
        menu.addItem(.separator())

        let settings = NSMenuItem(title: "Settings…", action: #selector(openSettings), keyEquivalent: ",")
        settings.target = self
        menu.addItem(settings)
        menu.addItem(NSMenuItem(title: "Quit Perch", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q"))
    }

    @objc func openDashboard() { DispatchQueue.main.async { self.showPopover() } }
    @objc func pickLanguage(_ sender: NSMenuItem) {
        if let id = sender.representedObject as? String, let l = model.languages.first(where: { $0.id == id }) {
            model.select(l)
        }
    }
    @objc func pickMode(_ sender: NSMenuItem) {
        if let raw = sender.representedObject as? String, let m = ShortcutMode(rawValue: raw) { model.mode = m }
    }
    @objc func toggleEnabled() { model.enabled.toggle() }
    @objc func openPermission() { model.openPermissionSettings() }
    @objc func openSettings() { showSettings() }

    var snippetsWindow: NSWindow?
    func showSnippets() {
        popover.performClose(nil)
        if snippetsWindow == nil {
            let w = NSWindow(contentViewController: NSHostingController(rootView: SnippetsView()))
            w.title = "Text Snippets"
            w.styleMask = [.titled, .closable]
            w.isReleasedWhenClosed = false
            w.center()
            snippetsWindow = w
        }
        NSApp.activate(ignoringOtherApps: true)
        snippetsWindow?.makeKeyAndOrderFront(nil)
    }

    var languagesWindow: NSWindow?
    func showLanguages() {
        popover.performClose(nil)
        if languagesWindow == nil {
            let w = NSWindow(contentViewController: NSHostingController(rootView: LanguagesView(m: model)))
            w.title = "Keyboard Languages"
            w.styleMask = [.titled, .closable]
            w.isReleasedWhenClosed = false
            w.center()
            languagesWindow = w
        }
        NSApp.activate(ignoringOtherApps: true)
        languagesWindow?.makeKeyAndOrderFront(nil)
    }

    func showSettings() {
        popover.performClose(nil)
        if window == nil {
            let w = NSWindow(contentViewController: NSHostingController(rootView: SettingsView(m: model)))
            w.title = "Perch"
            w.styleMask = [.titled, .closable]
            w.isReleasedWhenClosed = false
            w.center()
            window = w
        }
        NSApp.activate(ignoringOtherApps: true)
        window?.makeKeyAndOrderFront(nil)
    }
}

// MARK: - Moving over from the old name (LangSwitch)

/// The app used to be called LangSwitch (com.local.langswitch). On the first run under the new name,
/// copy its settings and its saved data (clipboard history, notes) so nothing is lost.
func migrateFromLangSwitch() {
    let d = UserDefaults.standard
    guard !d.bool(forKey: "migratedFromLangSwitch") else { return }
    d.set(true, forKey: "migratedFromLangSwitch")
    let old = "com.local.langswitch" as CFString
    let keys = CFPreferencesCopyKeyList(old, kCFPreferencesCurrentUser, kCFPreferencesAnyHost) as? [String] ?? []
    var hadSettings = false
    for k in keys where d.object(forKey: k) == nil {
        if let v = CFPreferencesCopyAppValue(k as CFString, old) { d.set(v, forKey: k); hadSettings = true }
    }
    if hadSettings { try? SMAppService.mainApp.register() }   // it started at login before, keep doing so

    let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
    let from = support.appendingPathComponent("LangSwitch"), to = support.appendingPathComponent("Perch")
    if FileManager.default.fileExists(atPath: from.path), !FileManager.default.fileExists(atPath: to.path) {
        try? FileManager.default.moveItem(at: from, to: to)
    }
}

// MARK: - Start

MainActor.assumeIsolated {
    migrateFromLangSwitch()
    let app = NSApplication.shared
    let delegate = AppDelegate()
    app.delegate = delegate
    app.setActivationPolicy(.accessory)
    withExtendedLifetime(delegate) { app.run() }
}
