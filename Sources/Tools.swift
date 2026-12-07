// Tools — quick toggles and utilities: keep awake, dark mode, Night Shift, desktop icons, Dock,
// microphone mute, lock / sleep screen, color picker, eject disks, speed test, clipboard history.

import Foundation
import AppKit
import IOKit.pwr_mgt
import CoreAudio
import ObjectiveC
import CryptoKit

// MARK: - Night Shift (CoreBrightness)

private enum NightShift {
    private static let cls: AnyClass? = {
        dlopen("/System/Library/PrivateFrameworks/CoreBrightness.framework/CoreBrightness", RTLD_NOW)
        return NSClassFromString("CBBlueLightClient")
    }()
    private static let client: NSObject? = (cls as? NSObject.Type)?.init()

    static var supported: Bool {
        guard let cls, let m = class_getClassMethod(cls, NSSelectorFromString("supportsBlueLightReduction")) else { return false }
        typealias F = @convention(c) (AnyClass, Selector) -> Bool
        return unsafeBitCast(method_getImplementation(m), to: F.self)(cls, NSSelectorFromString("supportsBlueLightReduction"))
    }

    static var enabled: Bool {
        guard let cls, let client else { return false }
        let sel = NSSelectorFromString("getBlueLightStatus:")
        guard let imp = class_getMethodImplementation(cls, sel) else { return false }
        typealias F = @convention(c) (AnyObject, Selector, UnsafeMutableRawPointer) -> Bool
        var status = [UInt8](repeating: 0, count: 64)   // { BOOL active; BOOL enabled; ... }
        guard unsafeBitCast(imp, to: F.self)(client, sel, &status) else { return false }
        return status[1] != 0
    }

    /// Warmth, 0 (least yellow) … 1 (most yellow).
    static var strength: Double {
        guard let cls, let client else { return 0.5 }
        let sel = NSSelectorFromString("getStrength:")
        guard let imp = class_getMethodImplementation(cls, sel) else { return 0.5 }
        typealias F = @convention(c) (AnyObject, Selector, UnsafeMutablePointer<Float>) -> Bool
        var v: Float = 0.5
        return unsafeBitCast(imp, to: F.self)(client, sel, &v) ? Double(v) : 0.5
    }

    static func setStrength(_ v: Double, commit: Bool) {
        guard let cls, let client else { return }
        let sel = NSSelectorFromString("setStrength:commit:")
        guard let imp = class_getMethodImplementation(cls, sel) else { return }
        typealias F = @convention(c) (AnyObject, Selector, Float, Bool) -> Bool
        _ = unsafeBitCast(imp, to: F.self)(client, sel, Float(max(0.05, min(1, v))), commit)
    }

    static func set(_ on: Bool) {
        guard let cls, let client else { return }
        let sel = NSSelectorFromString("setEnabled:")
        guard let imp = class_getMethodImplementation(cls, sel) else { return }
        typealias F = @convention(c) (AnyObject, Selector, Bool) -> Bool
        _ = unsafeBitCast(imp, to: F.self)(client, sel, on)
    }
}

// MARK: - Tool catalogue

enum ToolKind: String, CaseIterable, Identifiable {
    case keepAwake, darkMode, nightShift, mic, dock, icons, color, eject, lock, sleep, screensaver, speed
    case snap, appLanguage, fixLayout, snippets, mouseScroll, ctrlZoom, terminalKeys, ocr, timer, trash, downloads, dns
    var id: String { rawValue }

    var title: String {
        switch self {
        case .keepAwake: "Keep Awake"
        case .darkMode: "Dark Mode"
        case .nightShift: "Night Shift"
        case .mic: "Mute Mic"
        case .dock: "Hide Dock"
        case .icons: "Hide Icons"
        case .color: "Color Pick"
        case .eject: "Eject Disks"
        case .lock: "Lock"
        case .sleep: "Sleep Screen"
        case .screensaver: "Screensaver"
        case .speed: "Speed Test"
        case .snap: "Snap Windows"
        case .appLanguage: "App Language"
        case .fixLayout: "Fix Layout"
        case .snippets: "Snippets"
        case .mouseScroll: "Mouse Scroll"
        case .ctrlZoom: "Ctrl Zoom"
        case .terminalKeys: "Terminal Ctrl"
        case .ocr: "Copy Text"
        case .timer: "Timer"
        case .trash: "Empty Trash"
        case .downloads: "Clean Downloads"
        case .dns: "Flush DNS"
        }
    }

    var symbol: String {
        switch self {
        case .keepAwake: "cup.and.saucer.fill"
        case .darkMode: "moon.fill"
        case .nightShift: "sun.haze.fill"
        case .mic: "mic.fill"
        case .dock: "menubar.dock.rectangle"
        case .icons: "eye.slash"
        case .color: "eyedropper"
        case .eject: "eject.fill"
        case .lock: "lock.fill"
        case .sleep: "display"
        case .screensaver: "sparkles.tv"
        case .speed: "speedometer"
        case .snap: "rectangle.split.2x1"
        case .appLanguage: "character.bubble"
        case .fixLayout: "character.cursor.ibeam"
        case .snippets: "text.badge.plus"
        case .mouseScroll: "computermouse"
        case .ctrlZoom: "plus.magnifyingglass"
        case .terminalKeys: "terminal"
        case .ocr: "text.viewfinder"
        case .timer: "timer"
        case .trash: "trash"
        case .downloads: "arrow.down.circle"
        case .dns: "network.badge.shield.half.filled"
        }
    }

    var about: String {
        switch self {
        case .keepAwake: "Stops your Mac from going to sleep while it's on."
        case .darkMode: "Switches the whole Mac between Light and Dark appearance."
        case .nightShift: "Makes the screen warmer (more yellow) to be easier on your eyes."
        case .mic: "Mutes the current microphone so nothing can hear you."
        case .dock: "Hides the Dock until you move the pointer to the screen edge."
        case .icons: "Hides the files and folders on your desktop (Finder restarts for a moment)."
        case .color: "Click anywhere on screen to copy that pixel's colour."
        case .eject: "Safely ejects all external drives, SD cards and disk images."
        case .lock: "Locks the screen right away."
        case .sleep: "Turns the displays off right away. Move the mouse to wake them."
        case .screensaver: "Starts the screen saver."
        case .speed: "Measures your internet speed with Apple's built-in test."
        case .snap: "Move windows with the keyboard, like Win + arrows on Windows: halves, maximize, and to the other monitor."
        case .appLanguage: "Remembers the keyboard language you use in each app and switches to it when you go back to that app."
        case .fixLayout: "Typed in the wrong language? Select the text and press the shortcut to convert it to the other keyboard layout."
        case .snippets: "Type a short code (like ;date) anywhere and it's replaced with your saved text."
        case .mouseScroll: "Reverses the wheel of a normal mouse (Windows-style scrolling) while the trackpad keeps natural scrolling."
        case .ctrlZoom: "Hold Ctrl and turn the mouse wheel to zoom the app you're using in or out, like on Windows."
        case .terminalKeys: "In Terminal, iTerm, other terminals and the terminals inside Claude, VS Code and Cursor, Ctrl works like on Linux and Windows: Ctrl+C stops a command, Ctrl+D, Ctrl+R and the rest work too. Copy with Ctrl+Shift+C."
        case .ocr: "Drag over any part of the screen and the text in it is copied, even from pictures and videos."
        case .timer: "A countdown that plays a sound and shows a notification when it ends."
        case .trash: "Deletes everything in the Trash, after asking you first."
        case .downloads: "Moves old files from Downloads to the Trash, after showing you what will move."
        case .dns: "Clears the DNS cache, which can fix websites that won't load. macOS asks for your password."
        }
    }
}

// MARK: - Clipboard history

struct ClipItem: Identifiable, Equatable, Codable {
    var id = UUID()
    let text: String
    var date: Date
    var app: String? = nil      // app it was copied from
    var pinned = false
    var imageFile: String? = nil   // PNG in ClipStore.imageDir, for images and screenshots
    var imageSize: String? = nil   // "1280×720"
    var hash: String? = nil        // spots the same image copied twice
    var isImage: Bool { imageFile != nil }

    /// What the item is called in lists and searched against.
    var label: String { isImage ? "\(app == "Screenshot" ? "Screenshot" : "Image")\(imageSize.map { " · \($0)" } ?? "")" : text }
}

/// Saves clipboard history to ~/Library/Application Support/Perch/clipboard.json
/// (readable only by you) so it survives restarts.
enum ClipStore {
    static var url: URL {
        let dir = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Perch", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true,
                                                 attributes: [.posixPermissions: 0o700])
        return dir.appendingPathComponent("clipboard.json")
    }

    static func load() -> [ClipItem] {
        guard let data = try? Data(contentsOf: url) else { return [] }
        return (try? JSONDecoder().decode([ClipItem].self, from: data)) ?? []
    }

    static func save(_ items: [ClipItem]) {
        guard let data = try? JSONEncoder().encode(items) else { return }
        try? data.write(to: url, options: [.atomic, .completeFileProtection])
        try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
    }

    static func delete() { try? FileManager.default.removeItem(at: url) }

    static var imageDir: URL {
        let dir = url.deletingLastPathComponent().appendingPathComponent("images", isDirectory: true)
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true,
                                                 attributes: [.posixPermissions: 0o700])
        return dir
    }

    private static var cache: [String: NSImage] = [:]

    static func image(_ file: String) -> NSImage? {
        if let i = cache[file] { return i }
        let i = NSImage(contentsOf: imageDir.appendingPathComponent(file))
        if cache.count > 80 { cache.removeAll() }
        cache[file] = i
        return i
    }

    static func imageData(_ file: String) -> Data? { try? Data(contentsOf: imageDir.appendingPathComponent(file)) }

    /// Stores image data as PNG; returns (file name, "W×H", hash).
    static func storeImage(_ data: Data) -> (String, String, String)? {
        guard let rep = NSBitmapImageRep(data: data) else { return nil }
        let png = data.starts(with: [0x89, 0x50, 0x4E, 0x47]) ? data : rep.representation(using: .png, properties: [:])
        guard let png, png.count < 40_000_000 else { return nil }
        let hash = SHA256.hash(data: png).map { String(format: "%02x", $0) }.joined()
        let file = "\(hash.prefix(24)).png"
        let dest = imageDir.appendingPathComponent(file)
        if !FileManager.default.fileExists(atPath: dest.path) {
            try? png.write(to: dest, options: .atomic)
            try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: dest.path)
        }
        return (file, "\(rep.pixelsWide)×\(rep.pixelsHigh)", hash)
    }

    static func deleteImage(_ file: String) {
        cache[file] = nil
        try? FileManager.default.removeItem(at: imageDir.appendingPathComponent(file))
    }

    /// Removes image files no history item points to any more.
    static func pruneImages(keeping items: [ClipItem]) {
        let keep = Set(items.compactMap(\.imageFile))
        let files = (try? FileManager.default.contentsOfDirectory(atPath: imageDir.path)) ?? []
        for f in files where !keep.contains(f) { deleteImage(f) }
    }
}

// MARK: - Tools model

@MainActor final class Tools: ObservableObject {
    static let shared = Tools()

    @Published var keepAwake = false
    @Published var darkMode = false
    @Published var nightShift = false
    let nightShiftSupported = NightShift.supported
    @Published var desktopIconsHidden = false
    @Published var dockAutohide = false
    @Published var micMuted = false
    @Published var lastColor: String?
    @Published var speedRunning = false
    @Published var speedResult: String?
    @Published var clips: [ClipItem] = [] {
        didSet {
            guard clips != oldValue else { return }
            let still = Set(clips.compactMap(\.imageFile))
            for f in Set(oldValue.compactMap(\.imageFile)).subtracting(still) { ClipStore.deleteImage(f) }
            saveClips()
        }
    }
    @Published var clipScreenshots: Bool = UserDefaults.standard.object(forKey: "clipScreenshots") as? Bool ?? true {
        didSet { UserDefaults.standard.set(clipScreenshots, forKey: "clipScreenshots"); ScreenshotWatcher.shared.update() }
    }
    // Editing
    @Published var editing = false
    @Published var selected: ToolKind?
    @Published var hidden: Set<String> = Set(UserDefaults.standard.stringArray(forKey: "hiddenTools") ?? []) {
        didSet { UserDefaults.standard.set(Array(hidden), forKey: "hiddenTools") }
    }

    // Per-tool settings
    @Published var awakeMinutes: Int = UserDefaults.standard.integer(forKey: "awakeMinutes") {   // 0 = until turned off
        didSet { UserDefaults.standard.set(awakeMinutes, forKey: "awakeMinutes"); if keepAwake { restartKeepAwake() } }
    }
    @Published var awakeDisplay: Bool = UserDefaults.standard.object(forKey: "awakeDisplay") as? Bool ?? true {
        didSet { UserDefaults.standard.set(awakeDisplay, forKey: "awakeDisplay"); if keepAwake { restartKeepAwake() } }
    }
    @Published var awakeLeft: String?
    private var awakeUntil: Date?
    @Published var nightStrength: Double = 0.5
    @Published var colorFormat: String = UserDefaults.standard.string(forKey: "colorFormat") ?? "hex" {
        didSet { UserDefaults.standard.set(colorFormat, forKey: "colorFormat") }
    }
    @Published var speedSeconds: Int = UserDefaults.standard.object(forKey: "speedSeconds") as? Int ?? 20 {
        didSet { UserDefaults.standard.set(speedSeconds, forKey: "speedSeconds") }
    }
    @Published var clipLimit: Int = UserDefaults.standard.object(forKey: "clipLimit") as? Int ?? 50 {
        didSet { UserDefaults.standard.set(clipLimit, forKey: "clipLimit"); trimClips() }
    }
    @Published var clipRemember: Bool = UserDefaults.standard.object(forKey: "clipRemember") as? Bool ?? true {
        didSet {
            UserDefaults.standard.set(clipRemember, forKey: "clipRemember")
            if clipRemember { ClipStore.save(clips) } else { ClipStore.delete() }
        }
    }
    @Published var clipAutoPaste: Bool = UserDefaults.standard.object(forKey: "clipAutoPaste") as? Bool ?? true {
        didSet { UserDefaults.standard.set(clipAutoPaste, forKey: "clipAutoPaste") }
    }
    @Published var clipShortcut: ClipShortcut = ClipShortcut(rawValue: UserDefaults.standard.string(forKey: "clipShortcut") ?? "") ?? ClipShortcut.recommended {
        didSet { UserDefaults.standard.set(clipShortcut.rawValue, forKey: "clipShortcut"); ClipHotKey.register(clipShortcut) }
    }

    func isHidden(_ k: ToolKind) -> Bool { hidden.contains(k.rawValue) }
    func setHidden(_ k: ToolKind, _ h: Bool) { if h { hidden.insert(k.rawValue) } else { hidden.remove(k.rawValue) } }
    func edit(_ k: ToolKind) { selected = selected == k ? nil : k }

    func perform(_ k: ToolKind) {
        switch k {
        case .keepAwake: toggleKeepAwake()
        case .darkMode: toggleDarkMode()
        case .nightShift: toggleNightShift()
        case .mic: toggleMic()
        case .dock: toggleDock()
        case .icons: toggleDesktopIcons()
        case .color: pickColor()
        case .eject: ejectDisks()
        case .lock: lockScreen()
        case .sleep: sleepDisplays()
        case .screensaver: screenSaver()
        case .speed: runSpeedTest()
        case .snap: KeyTools.shared.snapOn.toggle()
        case .appLanguage: KeyTools.shared.appLanguageOn.toggle()
        case .fixLayout: KeyTools.shared.fixLayoutOn.toggle()
        case .snippets: KeyTools.shared.snippetsOn.toggle()
        case .mouseScroll: KeyTools.shared.reverseMouse.toggle()
        case .ctrlZoom: KeyTools.shared.ctrlZoom.toggle()
        case .terminalKeys: KeyTools.shared.terminalKeys.toggle()
        case .ocr: Extras.shared.copyTextFromScreen()
        case .timer: Extras.shared.toggleTimer()
        case .trash: Extras.shared.emptyTrash()
        case .downloads: Extras.shared.cleanDownloads()
        case .dns: Extras.shared.flushDNS()
        }
    }

    func isOn(_ k: ToolKind) -> Bool {
        switch k {
        case .keepAwake: keepAwake
        case .darkMode: darkMode
        case .nightShift: nightShift
        case .mic: micMuted
        case .dock: dockAutohide
        case .icons: desktopIconsHidden
        case .speed: speedRunning
        case .snap: KeyTools.shared.snapOn
        case .appLanguage: KeyTools.shared.appLanguageOn
        case .fixLayout: KeyTools.shared.fixLayoutOn
        case .snippets: KeyTools.shared.snippetsOn
        case .mouseScroll: KeyTools.shared.reverseMouse
        case .ctrlZoom: KeyTools.shared.ctrlZoom
        case .terminalKeys: KeyTools.shared.terminalKeys
        case .timer: Extras.shared.timerRunning
        default: false
        }
    }

    func setNightStrength(_ v: Double, commit: Bool) {
        nightStrength = v
        NightShift.setStrength(v, commit: commit)
    }

    @Published var axTrusted = AXIsProcessTrusted()

    @Published var clipboardOn: Bool {
        didSet {
            UserDefaults.standard.set(clipboardOn, forKey: "clipboardHistory")
            if !clipboardOn { clips = []; ClipStore.delete() }
            ScreenshotWatcher.shared.update()
        }
    }

    private var awakeID: IOPMAssertionID = 0
    private var pbCount = NSPasteboard.general.changeCount
    private var micSavedVolume: Float32?

    private init() {
        UserDefaults.standard.register(defaults: ["clipboardHistory": true])
        clipboardOn = UserDefaults.standard.bool(forKey: "clipboardHistory")
        if clipboardOn && clipRemember { clips = ClipStore.load() }
        ClipStore.pruneImages(keeping: clips)
    }

    private func saveClips() {
        if clipboardOn && clipRemember { ClipStore.save(clips) }
    }

    /// Keeps pinned items and the newest unpinned ones, up to the limit.
    private func trimClips() {
        var unpinned = 0
        let kept = clips.filter { c in
            if c.pinned { return true }
            unpinned += 1
            return unpinned <= clipLimit
        }
        if kept.count != clips.count { clips = kept }
    }

    func start() {
        refresh()
        let t = Timer(timeInterval: 0.5, repeats: true) { _ in Task { @MainActor in Tools.shared.pollClipboard() } }
        RunLoop.main.add(t, forMode: .common)
        ClipHotKey.register(clipShortcut)
        ScreenshotWatcher.shared.update()
        // Win+V and typing the picked item into your app both need Accessibility; ask once per launch.
        if clipboardOn && clipShortcut != .off && !AXIsProcessTrusted() {
            let opts = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary
            _ = AXIsProcessTrustedWithOptions(opts)
        }
    }

    /// Reads the current state of every toggle (called when the dashboard opens).
    func refresh() {
        darkMode = NSApp.effectiveAppearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
        nightShift = nightShiftSupported && NightShift.enabled
        if nightShiftSupported { nightStrength = NightShift.strength }
        desktopIconsHidden = (UserDefaults(suiteName: "com.apple.finder")?.object(forKey: "CreateDesktop") as? Bool) == false
        dockAutohide = UserDefaults(suiteName: "com.apple.dock")?.bool(forKey: "autohide") ?? false
        micMuted = Tools.inputMuted()
        axTrusted = AXIsProcessTrusted()
    }

    // MARK: Toggles

    func toggleKeepAwake() {
        if keepAwake { stopKeepAwake() } else { startKeepAwake() }
        let until = awakeMinutes > 0 ? " for \(Tools.durationText(awakeMinutes))" : ""
        HUD.shared.show(short: keepAwake ? "☕︎" : "💤", name: keepAwake ? "Keep Awake on\(until)" : "Keep Awake off")
    }

    private func startKeepAwake() {
        let type = awakeDisplay ? kIOPMAssertionTypePreventUserIdleDisplaySleep : kIOPMAssertionTypePreventUserIdleSystemSleep
        keepAwake = IOPMAssertionCreateWithName(type as CFString, IOPMAssertionLevel(kIOPMAssertionLevelOn),
                                                "Perch Keep Awake" as CFString, &awakeID) == kIOReturnSuccess
        awakeUntil = keepAwake && awakeMinutes > 0 ? Date().addingTimeInterval(Double(awakeMinutes) * 60) : nil
        updateAwakeLeft()
    }

    private func stopKeepAwake() {
        if keepAwake { IOPMAssertionRelease(awakeID) }
        keepAwake = false
        awakeUntil = nil
        awakeLeft = nil
    }

    private func restartKeepAwake() { stopKeepAwake(); startKeepAwake() }

    private func updateAwakeLeft() {
        guard keepAwake, let until = awakeUntil else { if awakeLeft != nil { awakeLeft = nil }; return }
        let left = until.timeIntervalSinceNow
        if left <= 0 { stopKeepAwake(); HUD.shared.show(short: "💤", name: "Keep Awake ended"); return }
        let m = Int((left / 60).rounded(.up))
        let text = m >= 60 ? "\(m / 60)h \(m % 60)m left" : "\(m)m left"
        if text != awakeLeft { awakeLeft = text }
    }

    static func durationText(_ minutes: Int) -> String {
        minutes == 0 ? "Until turned off" : minutes < 60 ? "\(minutes) min" : "\(minutes / 60) hour\(minutes >= 120 ? "s" : "")"
    }

    func toggleDarkMode() {
        runAppleScript("tell application \"System Events\" to tell appearance preferences to set dark mode to not dark mode")
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { Task { @MainActor in Tools.shared.refresh() } }
    }

    func toggleNightShift() {
        NightShift.set(!nightShift)
        nightShift = NightShift.enabled
    }

    func toggleDesktopIcons() {
        let hide = !desktopIconsHidden
        shell("/usr/bin/defaults", ["write", "com.apple.finder", "CreateDesktop", "-bool", hide ? "false" : "true"]) {
            shell("/usr/bin/killall", ["Finder"])
        }
        desktopIconsHidden = hide
    }

    func toggleDock() {
        let hide = !dockAutohide
        runAppleScript("tell application \"System Events\" to tell dock preferences to set autohide to \(hide)")
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { Task { @MainActor in Tools.shared.refresh() } }
    }

    func toggleMic() {
        let mute = !micMuted
        Tools.setInputMuted(mute, saved: &micSavedVolume)
        micMuted = Tools.inputMuted()
        HUD.shared.show(short: micMuted ? "🎙︎̸" : "🎙︎", name: micMuted ? "Microphone muted" : "Microphone on")
    }

    // MARK: Actions

    func lockScreen() {
        let h = dlopen("/System/Library/PrivateFrameworks/login.framework/Versions/Current/login", RTLD_NOW)
        typealias F = @convention(c) () -> Void
        if let p = dlsym(h, "SACLockScreenImmediate") { unsafeBitCast(p, to: F.self)() }
    }

    func sleepDisplays() { shell("/usr/bin/pmset", ["displaysleepnow"]) }

    func screenSaver() {
        NSWorkspace.shared.open(URL(fileURLWithPath: "/System/Library/CoreServices/ScreenSaverEngine.app"))
    }

    func pickColor() {
        NSColorSampler().show { color in
            guard let c = color?.usingColorSpace(.sRGB) else { return }
            let r = Int((c.redComponent * 255).rounded()), g = Int((c.greenComponent * 255).rounded()),
                b = Int((c.blueComponent * 255).rounded())
            let hex = String(format: "#%02X%02X%02X", r, g, b)
            Task { @MainActor in
                let text: String
                switch Tools.shared.colorFormat {
                case "rgb": text = "rgb(\(r), \(g), \(b))"
                case "hsl":
                    let (h, s, l) = Tools.hsl(c.redComponent, c.greenComponent, c.blueComponent)
                    text = "hsl(\(h), \(s)%, \(l)%)"
                case "swiftui":
                    text = String(format: "Color(red: %.3f, green: %.3f, blue: %.3f)", c.redComponent, c.greenComponent, c.blueComponent)
                default: text = hex
                }
                let pb = NSPasteboard.general
                pb.clearContents()
                pb.setString(text, forType: .string)
                Tools.shared.lastColor = hex
                HUD.shared.show(short: hex, name: "Copied \(text)")
            }
        }
    }

    static func hsl(_ r: CGFloat, _ g: CGFloat, _ b: CGFloat) -> (Int, Int, Int) {
        let mx = max(r, g, b), mn = min(r, g, b), l = (mx + mn) / 2
        guard mx != mn else { return (0, 0, Int((l * 100).rounded())) }
        let d = mx - mn
        let s = l > 0.5 ? d / (2 - mx - mn) : d / (mx + mn)
        var h: CGFloat
        if mx == r { h = (g - b) / d + (g < b ? 6 : 0) } else if mx == g { h = (b - r) / d + 2 } else { h = (r - g) / d + 4 }
        h *= 60
        return (Int(h.rounded()), Int((s * 100).rounded()), Int((l * 100).rounded()))
    }

    func ejectDisks() {
        let keys: [URLResourceKey] = [.volumeIsEjectableKey, .volumeIsRemovableKey, .volumeIsInternalKey, .volumeIsRootFileSystemKey]
        let vols = FileManager.default.mountedVolumeURLs(includingResourceValuesForKeys: keys, options: [.skipHiddenVolumes]) ?? []
        let targets = vols.filter { url in
            guard let v = try? url.resourceValues(forKeys: Set(keys)) else { return false }
            if v.volumeIsRootFileSystem == true { return false }
            return v.volumeIsEjectable == true || v.volumeIsRemovable == true || v.volumeIsInternal == false
        }
        guard !targets.isEmpty else { HUD.shared.show(short: "⏏︎", name: "No disks to eject"); return }
        var failed = 0
        for url in targets {
            do { try NSWorkspace.shared.unmountAndEjectDevice(at: url) } catch { failed += 1 }
        }
        let ok = targets.count - failed
        HUD.shared.show(short: "⏏︎", name: failed == 0 ? "Ejected \(ok) disk\(ok == 1 ? "" : "s")" : "\(failed) disk(s) in use")
    }

    /// Runs Apple's built-in `networkQuality` test (about 20 seconds).
    func runSpeedTest() {
        guard !speedRunning else { return }
        speedRunning = true
        speedResult = nil
        let seconds = String(speedSeconds)
        DispatchQueue.global(qos: .userInitiated).async {
            let p = Process()
            p.executableURL = URL(fileURLWithPath: "/usr/bin/networkQuality")
            p.arguments = ["-c", "-M", seconds]
            let out = Pipe()
            p.standardOutput = out
            p.standardError = Pipe()
            var text = "Speed test failed"
            do {
                try p.run()
                let data = out.fileHandleForReading.readDataToEndOfFile()
                p.waitUntilExit()
                if let j = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
                    func mbps(_ k: String) -> String {
                        guard let v = (j[k] as? NSNumber)?.doubleValue else { return "—" }
                        return String(format: v >= 100_000_000 ? "%.0f" : "%.1f", v / 1_000_000)
                    }
                    var parts = ["↓ \(mbps("dl_throughput")) Mbps", "↑ \(mbps("ul_throughput")) Mbps"]
                    if let rpm = (j["responsiveness"] as? NSNumber)?.doubleValue { parts.append("\(Int(rpm)) RPM") }
                    else if let rtt = (j["base_rtt"] as? NSNumber)?.doubleValue { parts.append("\(Int(rtt)) ms") }
                    text = parts.joined(separator: " · ")
                }
            } catch {}
            Task { @MainActor in
                Tools.shared.speedRunning = false
                Tools.shared.speedResult = text
            }
        }
    }

    // MARK: Clipboard

    private var suppressUntil = Date.distantPast

    /// Ignore clipboard changes for a moment (the layout fixer copies your selection to read it).
    func suppressClipboard(for seconds: TimeInterval) { suppressUntil = Date().addingTimeInterval(seconds) }

    private func pollClipboard() {
        Extras.shared.tick()
        updateAwakeLeft()
        let pb = NSPasteboard.general
        guard pb.changeCount != pbCount else { return }
        pbCount = pb.changeCount
        if Date() < suppressUntil { return }
        guard clipboardOn else { return }
        let types = pb.types?.map(\.rawValue) ?? []
        // Password managers mark secrets as concealed/transient; never record those.
        if types.contains("org.nspasteboard.ConcealedType") || types.contains("org.nspasteboard.TransientType") { return }
        let app = NSWorkspace.shared.frontmostApplication.flatMap { $0.bundleIdentifier == Bundle.main.bundleIdentifier ? nil : $0.localizedName }
        guard let s = pb.string(forType: .string), !s.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            // No text: maybe an image (⌃⇧⌘4 screenshots, "Copy Image"). Copied Finder files are skipped.
            if !types.contains("public.file-url"), let data = pb.data(forType: .png) ?? pb.data(forType: .tiff) {
                addImage(data, app: app)
            }
            return
        }
        var list = clips
        let pinned = list.first { $0.text == s }?.pinned ?? false
        let oldApp = list.first { $0.text == s }?.app
        list.removeAll { $0.text == s }
        list.insert(ClipItem(text: s, date: Date(), app: app ?? oldApp, pinned: pinned), at: 0)
        clips = list
        trimClips()
    }

    /// Adds an image to the top of the history (or moves it there if it's already in it).
    func addImage(_ data: Data, app: String?) {
        guard clipboardOn, let (file, size, hash) = ClipStore.storeImage(data) else { return }
        var list = clips
        let old = list.first { $0.hash == hash }
        list.removeAll { $0.hash == hash }
        list.insert(ClipItem(text: "", date: Date(), app: old?.app ?? app, pinned: old?.pinned ?? false,
                             imageFile: file, imageSize: size, hash: hash), at: 0)
        clips = list
        trimClips()
    }

    /// Puts an item back on the clipboard (text, or the image as PNG + TIFF).
    func writeToPasteboard(_ item: ClipItem) {
        let pb = NSPasteboard.general
        pb.clearContents()
        if let f = item.imageFile, let data = ClipStore.imageData(f) {
            pb.setData(data, forType: .png)
            if let tiff = NSImage(data: data)?.tiffRepresentation { pb.setData(tiff, forType: .tiff) }
        } else {
            pb.setString(item.text, forType: .string)
        }
    }

    func togglePin(_ item: ClipItem) {
        guard let i = clips.firstIndex(where: { $0.id == item.id }) else { return }
        clips[i].pinned.toggle()
    }

    func removeClip(_ item: ClipItem) { clips.removeAll { $0.id == item.id } }

    func copy(_ item: ClipItem) {
        writeToPasteboard(item)
        HUD.shared.show(short: "📋", name: item.isImage ? "Image copied" : "Copied")
    }

    /// Clears everything except pinned items.
    func clearClips() { clips = clips.filter(\.pinned) }

    // MARK: Helpers

    private func runAppleScript(_ source: String) {
        var err: NSDictionary?
        NSAppleScript(source: source)?.executeAndReturnError(&err)
        if err != nil {
            HUD.shared.show(short: "⚠︎", name: "Allow Perch to control System Events")
            NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Automation")!)
        }
    }

    private static func inputAddr(_ sel: AudioObjectPropertySelector) -> AudioObjectPropertyAddress {
        AudioObjectPropertyAddress(mSelector: sel, mScope: kAudioDevicePropertyScopeInput, mElement: kAudioObjectPropertyElementMain)
    }

    private static var defaultInput: AudioObjectID {
        var a = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultInputDevice,
                                           mScope: kAudioObjectPropertyScopeGlobal, mElement: kAudioObjectPropertyElementMain)
        var id = AudioObjectID(0)
        var size = UInt32(MemoryLayout<AudioObjectID>.size)
        AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &a, 0, nil, &size, &id)
        return id
    }

    static func inputMuted() -> Bool {
        let dev = defaultInput
        guard dev != 0 else { return false }
        var m = inputAddr(kAudioDevicePropertyMute)
        if AudioObjectHasProperty(dev, &m) {
            var v: UInt32 = 0
            var size = UInt32(MemoryLayout<UInt32>.size)
            AudioObjectGetPropertyData(dev, &m, 0, nil, &size, &v)
            return v != 0
        }
        var vol = inputAddr(kAudioDevicePropertyVolumeScalar)
        guard AudioObjectHasProperty(dev, &vol) else { return false }
        var v: Float32 = 1
        var size = UInt32(MemoryLayout<Float32>.size)
        AudioObjectGetPropertyData(dev, &vol, 0, nil, &size, &v)
        return v == 0
    }

    static func setInputMuted(_ mute: Bool, saved: inout Float32?) {
        let dev = defaultInput
        guard dev != 0 else { return }
        var m = inputAddr(kAudioDevicePropertyMute)
        var settable: DarwinBoolean = false
        if AudioObjectHasProperty(dev, &m), AudioObjectIsPropertySettable(dev, &m, &settable) == noErr, settable.boolValue {
            var v: UInt32 = mute ? 1 : 0
            AudioObjectSetPropertyData(dev, &m, 0, nil, UInt32(MemoryLayout<UInt32>.size), &v)
            return
        }
        var vol = inputAddr(kAudioDevicePropertyVolumeScalar)
        guard AudioObjectHasProperty(dev, &vol) else { return }
        var size = UInt32(MemoryLayout<Float32>.size)
        if mute {
            var cur: Float32 = 1
            AudioObjectGetPropertyData(dev, &vol, 0, nil, &size, &cur)
            if cur > 0 { saved = cur }
        }
        var v: Float32 = mute ? 0 : (saved ?? 0.75)
        AudioObjectSetPropertyData(dev, &vol, 0, nil, size, &v)
    }
}

private func shell(_ path: String, _ args: [String], then: (@Sendable () -> Void)? = nil) {
    let p = Process()
    p.executableURL = URL(fileURLWithPath: path)
    p.arguments = args
    p.terminationHandler = { _ in then?() }
    try? p.run()
}

// MARK: - Screenshot watcher

/// Adds screenshots saved as files (⇧⌘3, ⇧⌘4, ⇧⌘5) to clipboard history. It watches the folder macOS
/// saves screenshots to (Desktop unless changed) and picks files macOS has tagged as screen captures.
@MainActor final class ScreenshotWatcher {
    static let shared = ScreenshotWatcher()
    private var source: DispatchSourceFileSystemObject?
    private var seen = Set<String>()
    private var startedAt = Date()

    static var folder: URL {
        if let loc = UserDefaults(suiteName: "com.apple.screencapture")?.string(forKey: "location"), !loc.isEmpty {
            return URL(fileURLWithPath: (loc as NSString).expandingTildeInPath, isDirectory: true)
        }
        return FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Desktop", isDirectory: true)
    }

    func update() {
        let want = Tools.shared.clipboardOn && Tools.shared.clipScreenshots
        if want && source == nil { start() } else if !want { stop() }
    }

    private func start() {
        let fd = open(ScreenshotWatcher.folder.path, O_EVTONLY)
        guard fd >= 0 else { return }
        startedAt = Date()
        let src = DispatchSource.makeFileSystemObjectSource(fileDescriptor: fd, eventMask: [.write, .rename], queue: .main)
        src.setEventHandler {
            // macOS writes a hidden temp file first, then renames it; look a moment later.
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.6) { Task { @MainActor in ScreenshotWatcher.shared.scan() } }
        }
        src.setCancelHandler { close(fd) }
        src.resume()
        source = src
    }

    private func stop() {
        source?.cancel()
        source = nil
    }

    private func scan() {
        let dir = ScreenshotWatcher.folder
        let keys: [URLResourceKey] = [.creationDateKey, .isRegularFileKey]
        guard let files = try? FileManager.default.contentsOfDirectory(at: dir, includingPropertiesForKeys: keys,
                                                                       options: [.skipsHiddenFiles]) else { return }
        for url in files where !seen.contains(url.path) {
            guard let v = try? url.resourceValues(forKeys: Set(keys)), v.isRegularFile == true,
                  let created = v.creationDate, created >= startedAt.addingTimeInterval(-2),
                  Date().timeIntervalSince(created) < 120,
                  ScreenshotWatcher.isScreenCapture(url) else { continue }
            seen.insert(url.path)
            if let data = try? Data(contentsOf: url) { Tools.shared.addImage(data, app: "Screenshot") }
        }
    }

    /// macOS tags screenshots with the kMDItemIsScreenCapture attribute, whatever language the file name is in.
    private static func isScreenCapture(_ url: URL) -> Bool {
        getxattr(url.path, "com.apple.metadata:kMDItemIsScreenCapture", nil, 0, 0, 0) > 0
    }
}
