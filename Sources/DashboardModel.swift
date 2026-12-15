// DashboardModel — samples every tool on a timer and publishes the results for the popover.

import Foundation
import AppKit
import CoreGraphics
import CoreAudio

@MainActor final class Dashboard: ObservableObject {
    static let shared = Dashboard()

    // Header
    let hostName = Host.current().localizedName ?? "Mac"
    let chip = sysctlString("machdep.cpu.brand_string")
    @Published var uptime = ""

    // CPU
    @Published var cpuUser = 0.0
    @Published var cpuSys = 0.0
    @Published var cores: [Double] = []
    @Published var load: [Double] = [0, 0, 0]
    @Published var cpuHist = History()

    // Memory
    @Published var mem = MemInfo()
    @Published var memHist = History()

    // Network
    @Published var netDown = 0.0
    @Published var netUp = 0.0
    @Published var iface = ""
    @Published var ip = ""
    @Published var downHist = History()
    @Published var upHist = History()

    // Disk
    @Published var diskFree = 0.0
    @Published var diskTotal = 0.0
    @Published var diskRead = 0.0
    @Published var diskWrite = 0.0
    @Published var readHist = History()
    @Published var writeHist = History()

    // GPU & sensors
    @Published var gpu = 0.0
    @Published var gpuHist = History()
    @Published var sensors = Sensors()

    // Claude Code
    @Published var claude = ClaudeSummary()

    // Displays
    @Published var displays: [DisplayState] = []
    // Audio
    @Published var outputs: [AudioDevice] = []
    @Published var outputID: AudioObjectID = 0
    @Published var volume = 0.0
    @Published var volumeSettable = false
    @Published var muted = false
    @Published var playing: [NSRunningApplication] = []

    // Processes
    @Published var procs: [ProcRow] = []
    @Published var procsByMemory = false { didSet { procs = procReader.top(byMemory: procsByMemory, count: 6) } }

    var visible = false {
        didSet { if visible && !oldValue { onOpen() } }
    }

    private let cpuReader = CPUReader()
    private let netReader = NetReader()
    private let diskReader = DiskIOReader()
    private let procReader = ProcReader()
    private let claudeReader = ClaudeUsageReader()
    private lazy var smc = SMC()
    private var ddc: [CGDirectDisplayID: DDCLink] = [:]
    private var tick = 0
    private var lastClaude = Date.distantPast
    private var lastDisk = Date.distantPast
    private var volumeEditing = Date.distantPast

    private init() {}

    func start() {
        sample()
        let t = Timer(timeInterval: 2, repeats: true) { _ in Task { @MainActor in Dashboard.shared.sample() } }
        RunLoop.main.add(t, forMode: .common)
        NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification,
                                               object: nil, queue: .main) { _ in
            Task { @MainActor in Dashboard.shared.reloadDisplays() }
        }
        reloadDisplays()
        refreshClaude()
    }

    private func onOpen() {
        sampleDetails()
        refreshAudio()
        if Date().timeIntervalSince(lastClaude) > 30 { refreshClaude() }
    }

    /// Cheap stats every 2 s so the graphs have history; the rest only while the popover is open.
    func sample() {
        tick += 1
        let c = cpuReader.read()
        cpuUser = c.user; cpuSys = c.sys; cores = c.cores
        cpuHist.add(c.user + c.sys)
        load = loadAverage()

        mem = readMemory()
        memHist.add(mem.total > 0 ? mem.used / mem.total : 0)

        let n = netReader.read()
        netDown = n.down; netUp = n.up
        downHist.add(n.down); upHist.add(n.up)
        if iface != netReader.iface || tick % 15 == 0 { netReader.refreshIP() }
        iface = netReader.iface; ip = netReader.ip

        let d = diskReader.read()
        diskRead = d.read; diskWrite = d.write
        readHist.add(d.read); writeHist.add(d.write)

        gpu = gpuUtilization()
        gpuHist.add(gpu)

        procReader.sample()
        if visible { sampleDetails() }
    }

    private func sampleDetails() {
        uptime = fmtUptime(Date().timeIntervalSince(bootTime()))
        if Date().timeIntervalSince(lastDisk) > 10 {
            (diskFree, diskTotal) = diskSpace()
            lastDisk = Date()
        }
        sensors = smc.read()
        procs = procReader.top(byMemory: procsByMemory, count: 6)
        if tick % 2 == 0 { refreshAudio() }
        if Date().timeIntervalSince(lastClaude) > 60 { refreshClaude() }
    }

    // MARK: Claude

    func refreshClaude() {
        lastClaude = Date()
        claudeReader.refresh { s in Task { @MainActor in Dashboard.shared.claude = s } }
    }

    // MARK: Displays

    func reloadDisplays() {
        var list = Displays.list()
        for i in list.indices {
            if let old = displays.first(where: { $0.id == list[i].id }), old.brightnessKnown, !list[i].builtin {
                list[i].brightness = old.brightness
                list[i].brightnessKnown = true
                list[i].maxValue = old.maxValue
                list[i].canBrightness = old.canBrightness
            }
        }
        for i in list.indices {
            let k = list[i].key
            list[i].reduceWhite = UserDefaults.standard.bool(forKey: "whitepoint-\(k)")
            list[i].whiteStrength = UserDefaults.standard.object(forKey: "whitepointStrength-\(k)") as? Double ?? 0.25
        }
        displays = list
        if list.contains(where: \.reduceWhite) {
            Displays.applyWhitePoints(list, reset: false)
        }
        for d in list where !d.builtin && !d.brightnessKnown {
            let id = d.id
            DispatchQueue.global(qos: .userInitiated).async {
                let link = DDCLink.forDisplay(id)
                let value = link?.read(0x10)
                let input = link?.read(0x60).map { $0.current & 0xFF }
                Task { @MainActor in Dashboard.shared.ddcReady(id, link, value, input) }
            }
        }
    }

    private func ddcReady(_ id: CGDirectDisplayID, _ link: DDCLink?, _ value: (current: Int, max: Int)?, _ input: Int?) {
        ddc[id] = link
        guard let i = displays.firstIndex(where: { $0.id == id }) else { return }
        displays[i].canBrightness = link != nil
        displays[i].canInput = link != nil
        displays[i].input = input
        let saved = UserDefaults.standard.object(forKey: "brightness-\(displays[i].key)") as? Double
        if let value {
            displays[i].maxValue = value.max
            displays[i].brightness = Double(value.current) / Double(value.max)
        } else {
            displays[i].brightness = saved ?? 1   // some monitors accept DDC writes but never answer reads
        }
        displays[i].brightnessKnown = true
    }

    func setBrightness(_ id: CGDirectDisplayID, _ v: Double) {
        guard let i = displays.firstIndex(where: { $0.id == id }) else { return }
        displays[i].brightness = v
        if displays[i].builtin {
            Displays.setBuiltinBrightness(v, id)
        } else if let link = ddc[id] {
            link.write(0x10, Int((v * Double(displays[i].maxValue)).rounded()))
            UserDefaults.standard.set(v, forKey: "brightness-\(displays[i].key)")
        }
    }

    /// Switches a monitor to another input (e.g. a laptop on HDMI 2). Asks first: this Mac's picture
    /// leaves that screen until you switch back with the monitor's buttons or from the other computer.
    func setInput(_ id: CGDirectDisplayID, _ value: Int) {
        guard let i = displays.firstIndex(where: { $0.id == id }), let link = ddc[id] else { return }
        NSApp.activate(ignoringOtherApps: true)
        let a = NSAlert()
        a.messageText = "Switch \(displays[i].name) to \(MonitorInputs.name(value))?"
        a.informativeText = "This Mac's picture will leave that screen. To come back, use the monitor's own buttons (or Perch on the other screen)."
        a.addButton(withTitle: "Switch")
        a.addButton(withTitle: "Cancel")
        guard a.runModal() == .alertFirstButtonReturn else { return }
        link.write(0x60, value)
        displays[i].input = value
    }

    func setReduceWhite(_ id: CGDirectDisplayID, _ on: Bool) {
        guard let i = displays.firstIndex(where: { $0.id == id }) else { return }
        displays[i].reduceWhite = on
        UserDefaults.standard.set(on, forKey: "whitepoint-\(displays[i].key)")
        Displays.applyWhitePoints(displays, reset: !on)
    }

    func setWhiteStrength(_ id: CGDirectDisplayID, _ v: Double) {
        guard let i = displays.firstIndex(where: { $0.id == id }) else { return }
        displays[i].whiteStrength = v
        UserDefaults.standard.set(v, forKey: "whitepointStrength-\(displays[i].key)")
        Displays.applyWhitePoints(displays, reset: false)
    }

    func setMode(_ id: CGDirectDisplayID, _ mode: ModeOption) {
        Displays.setMode(mode.mode, on: id)
        if let i = displays.firstIndex(where: { $0.id == id }) { displays[i].currentMode = mode.id }
    }

    // MARK: Audio

    func refreshAudio() {
        outputs = Audio.outputDevices()
        outputID = Audio.defaultOutput
        if Date().timeIntervalSince(volumeEditing) > 1.5, let v = Audio.volume(outputID) {
            volume = v.value
            volumeSettable = v.settable
        } else if Audio.volume(outputID) == nil {
            volumeSettable = false
        }
        muted = Audio.isMuted(outputID)
        playing = Audio.playingApps()
    }

    func selectOutput(_ id: AudioObjectID) {
        Audio.defaultOutput = id
        refreshAudio()
    }

    func setVolume(_ v: Double) {
        volumeEditing = Date()
        volume = v
        Audio.setVolume(outputID, v)
        muted = false
    }

    // MARK: Processes

    func quit(_ p: ProcRow) {
        if let app = p.app { app.terminate() } else { kill(p.id, SIGTERM) }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.6) {
            Task { @MainActor in
                let d = Dashboard.shared
                d.procReader.sample()
                d.procs = d.procReader.top(byMemory: d.procsByMemory, count: 6)
            }
        }
    }
}
