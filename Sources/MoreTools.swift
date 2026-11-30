// MoreTools — copy text from screen (OCR), timer, world clocks, Bluetooth batteries, network details,
// cleanup (Trash, old Downloads, DNS cache) and a quick-notes scratchpad.

import AppKit
import Vision
import UserNotifications
import SystemConfiguration

@MainActor final class Extras: ObservableObject {
    static let shared = Extras()
    private let d = UserDefaults.standard

    private init() {
        clocks = d.stringArray(forKey: "worldClocks") ?? ["Europe/London", "America/New_York", "Asia/Dubai"]
        notes = (try? String(contentsOf: Extras.notesURL, encoding: .utf8)) ?? ""
    }

    // MARK: OCR

    @Published var ocrBusy = false

    /// Lets you drag over any part of the screen, reads the text in it and copies it.
    func copyTextFromScreen() {
        guard !ocrBusy else { return }
        ocrBusy = true
        let tmp = FileManager.default.temporaryDirectory.appendingPathComponent("perch-ocr-\(UUID().uuidString).png")
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
        p.arguments = ["-i", "-x", tmp.path]
        p.terminationHandler = { _ in
            let text = Extras.recognize(tmp)
            try? FileManager.default.removeItem(at: tmp)
            Task { @MainActor in
                Extras.shared.ocrBusy = false
                guard let text else { return }   // cancelled
                guard !text.isEmpty else { HUD.shared.show(short: "🔍", name: "No text found"); return }
                let pb = NSPasteboard.general
                pb.clearContents()
                pb.setString(text, forType: .string)
                HUD.shared.show(short: "🔍", name: "Copied \(text.count) characters")
            }
        }
        do { try p.run() } catch { ocrBusy = false }
    }

    nonisolated static func recognize(_ url: URL) -> String? {
        guard let img = NSImage(contentsOf: url), let cg = img.cgImage(forProposedRect: nil, context: nil, hints: nil) else { return nil }
        let req = VNRecognizeTextRequest()
        req.recognitionLevel = .accurate
        req.usesLanguageCorrection = true
        req.automaticallyDetectsLanguage = true
        if let supported = try? req.supportedRecognitionLanguages() {
            let wanted = ["en-US", "ar-SA", "fa-IR", "tr-TR", "de-DE", "fr-FR"].filter(supported.contains)
            if !wanted.isEmpty { req.recognitionLanguages = wanted }
        }
        try? VNImageRequestHandler(cgImage: cg).perform([req])
        let lines = (req.results ?? [])
            .sorted { $0.boundingBox.maxY > $1.boundingBox.maxY }
            .compactMap { $0.topCandidates(1).first?.string }
        return lines.joined(separator: "\n")
    }

    // MARK: Timer

    @Published var timerEnd: Date?
    @Published var timerLeft = ""
    @Published var timerMinutes: Int = UserDefaults.standard.object(forKey: "timerMinutes") as? Int ?? 25 {
        didSet { d.set(timerMinutes, forKey: "timerMinutes") }
    }
    var timerRunning: Bool { timerEnd != nil }

    func toggleTimer() {
        if timerRunning { timerEnd = nil; timerLeft = ""; return }
        UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound]) { _, _ in }
        timerEnd = Date().addingTimeInterval(Double(timerMinutes) * 60)
        tick()
        HUD.shared.show(short: "⏱", name: "Timer: \(timerMinutes) min")
    }

    /// Called twice a second.
    func tick() {
        guard let end = timerEnd else { return }
        let left = end.timeIntervalSinceNow
        if left <= 0 {
            timerEnd = nil
            timerLeft = ""
            NSSound(named: "Glass")?.play()
            HUD.shared.show(short: "⏰", name: "Time's up")
            let c = UNMutableNotificationContent()
            c.title = "Time's up"
            c.body = "Your \(timerMinutes)-minute timer has finished."
            c.sound = .default
            UNUserNotificationCenter.current().add(UNNotificationRequest(identifier: UUID().uuidString, content: c, trigger: nil))
            return
        }
        let s = Int(left.rounded(.up))
        let text = s >= 3600 ? String(format: "%d:%02d:%02d", s / 3600, s / 60 % 60, s % 60) : String(format: "%d:%02d", s / 60, s % 60)
        if text != timerLeft { timerLeft = text }
    }

    // MARK: World clocks

    @Published var clocks: [String] { didSet { d.set(clocks, forKey: "worldClocks") } }

    static let cities: [(String, String)] = [
        ("Erbil", "Asia/Baghdad"), ("Baghdad", "Asia/Baghdad"), ("Tehran", "Asia/Tehran"), ("Istanbul", "Europe/Istanbul"),
        ("Dubai", "Asia/Dubai"), ("Riyadh", "Asia/Riyadh"), ("Cairo", "Africa/Cairo"), ("London", "Europe/London"),
        ("Berlin", "Europe/Berlin"), ("Paris", "Europe/Paris"), ("Stockholm", "Europe/Stockholm"), ("Moscow", "Europe/Moscow"),
        ("New York", "America/New_York"), ("Chicago", "America/Chicago"), ("Los Angeles", "America/Los_Angeles"),
        ("Toronto", "America/Toronto"), ("São Paulo", "America/Sao_Paulo"), ("Delhi", "Asia/Kolkata"),
        ("Beijing", "Asia/Shanghai"), ("Singapore", "Asia/Singapore"), ("Tokyo", "Asia/Tokyo"), ("Sydney", "Australia/Sydney"),
        ("UTC", "UTC"),
    ]

    static func cityName(_ zone: String) -> String {
        cities.first { $0.1 == zone }?.0 ?? zone.split(separator: "/").last.map { $0.replacingOccurrences(of: "_", with: " ") } ?? zone
    }

    func addClock(_ zone: String) { if !clocks.contains(zone) { clocks.append(zone) } }
    func removeClock(_ zone: String) { clocks.removeAll { $0 == zone } }

    // MARK: Bluetooth batteries

    struct BTDevice: Identifiable, Equatable {
        let id: String
        let kind: String
        let levels: [(String, Int)]
        static func == (a: BTDevice, b: BTDevice) -> Bool { a.id == b.id && a.levels.map(\.1) == b.levels.map(\.1) }
    }

    @Published var devices: [BTDevice] = []
    private var lastDevices = Date.distantPast
    private var loadingDevices = false

    func refreshDevices(force: Bool = false) {
        guard !loadingDevices, force || Date().timeIntervalSince(lastDevices) > 60 else { return }
        loadingDevices = true
        lastDevices = Date()
        DispatchQueue.global(qos: .utility).async {
            let found = Extras.readBluetooth()
            Task { @MainActor in
                Extras.shared.devices = found
                Extras.shared.loadingDevices = false
            }
        }
    }

    nonisolated private static func readBluetooth() -> [BTDevice] {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/sbin/system_profiler")
        p.arguments = ["SPBluetoothDataType", "-json"]
        let out = Pipe()
        p.standardOutput = out
        p.standardError = Pipe()
        guard (try? p.run()) != nil else { return [] }
        let data = out.fileHandleForReading.readDataToEndOfFile()
        p.waitUntilExit()
        guard let root = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let bt = (root["SPBluetoothDataType"] as? [[String: Any]])?.first,
              let connected = bt["device_connected"] as? [[String: Any]] else { return [] }
        var list: [BTDevice] = []
        for entry in connected {
            for (name, value) in entry {
                guard let info = value as? [String: Any] else { continue }
                var levels: [(String, Int)] = []
                for (k, label) in [("device_batteryLevelMain", ""), ("device_batteryLevelLeft", "L"),
                                   ("device_batteryLevelRight", "R"), ("device_batteryLevelCase", "Case"),
                                   ("device_batteryLevel", "")] {
                    if let s = info[k] as? String, let n = Int(s.replacingOccurrences(of: "%", with: "")) { levels.append((label, n)) }
                }
                guard !levels.isEmpty else { continue }
                list.append(BTDevice(id: name, kind: info["device_minorType"] as? String ?? "", levels: levels))
            }
        }
        return list.sorted { $0.id < $1.id }
    }

    // MARK: Network details

    @Published var publicIP: String?
    @Published var router = ""
    @Published var dns: [String] = []
    @Published var ping: String?
    @Published var pinging = false

    func refreshNetwork() {
        if let store = SCDynamicStoreCreate(nil, "Perch" as CFString, nil, nil) {
            let v4 = SCDynamicStoreCopyValue(store, "State:/Network/Global/IPv4" as CFString) as? [String: Any]
            router = v4?["Router"] as? String ?? ""
            let d = SCDynamicStoreCopyValue(store, "State:/Network/Global/DNS" as CFString) as? [String: Any]
            dns = d?["ServerAddresses"] as? [String] ?? []
        }
    }

    /// Asks api.ipify.org (only when you press the button) which address the internet sees.
    func fetchPublicIP() {
        publicIP = "…"
        URLSession.shared.dataTask(with: URL(string: "https://api.ipify.org")!) { data, _, _ in
            let ip = data.flatMap { String(data: $0, encoding: .utf8) }?.trimmingCharacters(in: .whitespacesAndNewlines)
            Task { @MainActor in Extras.shared.publicIP = (ip?.isEmpty == false) ? ip : "Unavailable" }
        }.resume()
    }

    func runPing() {
        guard !pinging else { return }
        pinging = true
        ping = nil
        DispatchQueue.global(qos: .userInitiated).async {
            let p = Process()
            p.executableURL = URL(fileURLWithPath: "/sbin/ping")
            p.arguments = ["-c", "4", "-t", "6", "1.1.1.1"]
            let out = Pipe()
            p.standardOutput = out
            p.standardError = Pipe()
            var result = "No reply"
            if (try? p.run()) != nil {
                let text = String(data: out.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8) ?? ""
                p.waitUntilExit()
                // "round-trip min/avg/max/stddev = 10.1/12.3/15.0/1.2 ms" and "4 packets received"
                if let line = text.split(separator: "\n").first(where: { $0.contains("min/avg/max") }),
                   let nums = line.split(separator: "=").last?.split(separator: "/"), nums.count >= 2 {
                    let loss = text.split(separator: "\n").first { $0.contains("packet loss") }
                        .flatMap { $0.split(separator: ",").first { $0.contains("loss") } }?
                        .trimmingCharacters(in: .whitespaces) ?? ""
                    result = "\(nums[1].trimmingCharacters(in: .whitespaces)) ms average · \(loss)"
                }
            }
            Task { @MainActor in
                Extras.shared.ping = result
                Extras.shared.pinging = false
            }
        }
    }

    // MARK: Cleanup

    private func confirm(_ title: String, _ text: String, _ button: String) -> Bool {
        NSApp.activate(ignoringOtherApps: true)
        let a = NSAlert()
        a.messageText = title
        a.informativeText = text
        a.alertStyle = .warning
        a.addButton(withTitle: button)
        a.addButton(withTitle: "Cancel")
        return a.runModal() == .alertFirstButtonReturn
    }

    private func appleScript(_ src: String) -> NSAppleEventDescriptor? {
        var err: NSDictionary?
        let r = NSAppleScript(source: src)?.executeAndReturnError(&err)
        return err == nil ? r : nil
    }

    func emptyTrash() {
        guard let count = appleScript("tell application \"Finder\" to count items of trash")?.int32Value else {
            HUD.shared.show(short: "⚠︎", name: "Allow Perch to control Finder")
            NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Automation")!)
            return
        }
        guard count > 0 else { HUD.shared.show(short: "🗑", name: "Trash is already empty"); return }
        guard confirm("Empty the Trash?", "\(count) item\(count == 1 ? "" : "s") will be deleted for good. This can't be undone.",
                      "Empty Trash") else { return }
        _ = appleScript("tell application \"Finder\" to empty trash")
        HUD.shared.show(short: "🗑", name: "Trash emptied")
    }

    @Published var downloadsDays: Int = UserDefaults.standard.object(forKey: "downloadsDays") as? Int ?? 30 {
        didSet { d.set(downloadsDays, forKey: "downloadsDays") }
    }

    /// Moves files you added to Downloads more than N days ago to the Trash (you can still put them back).
    func cleanDownloads() {
        let dir = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Downloads")
        let keys: [URLResourceKey] = [.addedToDirectoryDateKey, .contentModificationDateKey, .totalFileAllocatedSizeKey,
                                      .fileAllocatedSizeKey, .isDirectoryKey]
        guard let items = try? FileManager.default.contentsOfDirectory(at: dir, includingPropertiesForKeys: keys,
                                                                       options: [.skipsHiddenFiles]) else {
            HUD.shared.show(short: "⚠︎", name: "Can't read Downloads")
            return
        }
        let cutoff = Date().addingTimeInterval(-Double(downloadsDays) * 86_400)
        var old: [URL] = []
        var bytes = 0
        for url in items {
            guard let v = try? url.resourceValues(forKeys: Set(keys)) else { continue }
            let added = v.addedToDirectoryDate ?? v.contentModificationDate ?? Date()
            guard added < cutoff else { continue }
            old.append(url)
            bytes += v.totalFileAllocatedSize ?? v.fileAllocatedSize ?? 0
        }
        guard !old.isEmpty else { HUD.shared.show(short: "🧹", name: "Nothing older than \(downloadsDays) days"); return }
        let examples = old.prefix(5).map(\.lastPathComponent).joined(separator: "\n")
        guard confirm("Move \(old.count) old download\(old.count == 1 ? "" : "s") to the Trash?",
                      "These were added more than \(downloadsDays) days ago (\(fmtBytes(Double(bytes)))). You can put them back from the Trash.\n\n\(examples)\(old.count > 5 ? "\n…" : "")",
                      "Move to Trash") else { return }
        NSWorkspace.shared.recycle(old) { moved, _ in
            Task { @MainActor in HUD.shared.show(short: "🧹", name: "Moved \(moved.count) to Trash") }
        }
    }

    /// Clears the DNS cache; macOS asks for your password.
    func flushDNS() {
        let ok = appleScript("do shell script \"dscacheutil -flushcache; killall -HUP mDNSResponder\" with administrator privileges") != nil
        HUD.shared.show(short: "🌐", name: ok ? "DNS cache cleared" : "Cancelled")
    }

    // MARK: Notes

    static var notesURL: URL { ClipStore.url.deletingLastPathComponent().appendingPathComponent("notes.txt") }
    @Published var notes: String { didSet { scheduleNotesSave() } }
    private var notesSave: DispatchWorkItem?

    private func scheduleNotesSave() {
        notesSave?.cancel()
        let text = notes
        let w = DispatchWorkItem {
            try? text.write(to: Extras.notesURL, atomically: true, encoding: .utf8)
            try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: Extras.notesURL.path)
        }
        notesSave = w
        DispatchQueue.global(qos: .utility).asyncAfter(deadline: .now() + 0.8, execute: w)
    }
}
