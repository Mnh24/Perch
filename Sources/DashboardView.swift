// DashboardView — the menu bar popover: stat cards, keyboard language, Claude usage, displays, audio, processes.

import SwiftUI
import AppKit
import CoreAudio

// MARK: - Building blocks

struct Card<Content: View>: View {
    let title: String
    let icon: String
    var accessory: AnyView? = nil
    @ViewBuilder var content: Content

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 6) {
                Image(systemName: icon).font(.system(size: 11)).frame(width: 14)
                Text(title).font(.system(size: 11, weight: .semibold))
                Spacer(minLength: 0)
                if let accessory { accessory }
            }
            .foregroundStyle(.secondary)
            content
        }
        .padding(11)
        .frame(maxWidth: .infinity, alignment: .topLeading)
        .background(RoundedRectangle(cornerRadius: 11, style: .continuous).fill(Color.primary.opacity(0.06)))
    }
}

struct Big: View {
    let text: String
    var body: some View {
        Text(text).font(.system(size: 19, weight: .bold)).lineLimit(1).minimumScaleFactor(0.6)
    }
}

struct Small: View {
    let text: String
    var body: some View {
        Text(text).font(.system(size: 11)).foregroundStyle(.secondary).lineLimit(1).minimumScaleFactor(0.8)
    }
}

struct Bar: View {
    let value: Double
    var color: Color = .accentColor
    var body: some View {
        GeometryReader { g in
            ZStack(alignment: .leading) {
                Capsule().fill(Color.primary.opacity(0.12))
                Capsule().fill(color).frame(width: g.size.width * CGFloat(max(0, min(1, value))))
            }
        }
        .frame(height: 5)
    }
}

struct Sparkline: View {
    let values: [Double]
    var maxValue: Double? = nil
    var color: Color = .accentColor
    var fill = false

    var body: some View {
        GeometryReader { g in
            let mx = max(maxValue ?? (values.max() ?? 0), 0.000_001)
            let step = g.size.width / CGFloat(History.cap - 1)
            let pts = values.enumerated().map { i, v in
                CGPoint(x: g.size.width - CGFloat(values.count - 1 - i) * step,
                        y: g.size.height * (1 - CGFloat(min(max(v / mx, 0), 1))) + 0.75)
            }
            ZStack {
                if fill, let first = pts.first, let last = pts.last {
                    Path { p in
                        p.move(to: CGPoint(x: first.x, y: g.size.height))
                        pts.forEach { p.addLine(to: $0) }
                        p.addLine(to: CGPoint(x: last.x, y: g.size.height))
                        p.closeSubpath()
                    }
                    .fill(LinearGradient(colors: [color.opacity(0.35), color.opacity(0.02)], startPoint: .top, endPoint: .bottom))
                }
                Path { p in
                    guard let first = pts.first else { return }
                    p.move(to: first)
                    pts.dropFirst().forEach { p.addLine(to: $0) }
                }
                .stroke(color, style: StrokeStyle(lineWidth: 1.3, lineJoin: .round))
            }
        }
    }
}

struct IconButton: View {
    let symbol: String
    let help: String
    let action: () -> Void
    var body: some View {
        Button(action: action) {
            Image(systemName: symbol).font(.system(size: 13)).foregroundStyle(.secondary).frame(width: 22, height: 22)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help(help)
    }
}

struct ToolTile: View {
    let symbol: String
    let title: String
    let on: Bool
    var swatch: String? = nil
    var selected = false
    var dimmed = false
    let action: () -> Void
    @State private var hover = false

    var body: some View {
        Button(action: action) {
            VStack(spacing: 4) {
                ZStack {
                    Circle().fill(on ? Color.accentColor : Color.primary.opacity(hover ? 0.16 : 0.1))
                    if let swatch, let c = Color(hex: swatch) {
                        Circle().fill(c).padding(5)
                    } else {
                        Image(systemName: symbol).font(.system(size: 13, weight: .medium))
                            .foregroundStyle(on ? Color.white : Color.primary)
                    }
                }
                .frame(width: 34, height: 34)
                .overlay(Circle().stroke(Color.accentColor, lineWidth: selected ? 2 : 0).padding(-3))
                Text(title).font(.system(size: 10)).foregroundStyle(.secondary).lineLimit(1).minimumScaleFactor(0.75)
            }
            .frame(maxWidth: .infinity)
            .padding(.vertical, 4)
            .opacity(dimmed ? 0.35 : 1)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hover = $0 }
        .help(title)
    }
}

/// Inline settings for one Quick Tool.
struct ToolSettings: View {
    let kind: ToolKind
    @ObservedObject var tools: Tools
    @ObservedObject var keys = KeyTools.shared
    @ObservedObject var extras = Extras.shared

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Image(systemName: kind.symbol).foregroundStyle(Color.accentColor)
                Text(kind.title).font(.system(size: 12, weight: .semibold))
                Spacer()
                Button { tools.selected = nil } label: { Image(systemName: "xmark.circle.fill").foregroundStyle(.tertiary) }
                    .buttonStyle(.plain)
            }
            Text(kind.about).font(.system(size: 11)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            options
            Toggle("Show in Quick Tools", isOn: Binding(get: { !tools.isHidden(kind) }, set: { tools.setHidden(kind, !$0) }))
                .toggleStyle(.switch).controlSize(.mini).font(.system(size: 11))
        }
        .padding(10)
        .background(RoundedRectangle(cornerRadius: 9).fill(Color.primary.opacity(0.06)))
        .padding(.top, 4)
    }

    @ViewBuilder private var options: some View {
        switch kind {
        case .nightShift:
            row("Warmth") {
                Image(systemName: "sun.max").font(.system(size: 10)).foregroundStyle(.secondary)
                Slider(value: Binding(get: { tools.nightStrength }, set: { tools.setNightStrength($0, commit: false) }),
                       in: 0.05...1) { editing in if !editing { tools.setNightStrength(tools.nightStrength, commit: true) } }
                    .controlSize(.small)
                Image(systemName: "sun.haze.fill").font(.system(size: 10)).foregroundStyle(Color.orange)
                Text("\(Int(tools.nightStrength * 100))%").font(.system(size: 11).monospacedDigit()).frame(width: 34, alignment: .trailing)
            }
            HStack(spacing: 6) {
                ForEach([("Light", 0.2), ("Medium", 0.5), ("Warm", 0.8)], id: \.0) { name, v in
                    Button(name) { tools.setNightStrength(v, commit: true) }.controlSize(.small)
                }
                Spacer()
                Button("Schedule…") {
                    NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.Displays-Settings.extension")!)
                }
                .buttonStyle(.link).font(.system(size: 11))
            }
        case .keepAwake:
            row("Duration") {
                Picker("", selection: $tools.awakeMinutes) {
                    ForEach([0, 15, 30, 60, 120, 240, 480], id: \.self) { Text(Tools.durationText($0)).tag($0) }
                }
                .labelsHidden().controlSize(.small).frame(width: 150)
                Spacer()
            }
            Toggle("Keep the screen on too (otherwise only the Mac stays awake)", isOn: $tools.awakeDisplay)
                .toggleStyle(.checkbox).font(.system(size: 11))
        case .color:
            row("Copy as") {
                Picker("", selection: $tools.colorFormat) {
                    Text("HEX").tag("hex")
                    Text("RGB").tag("rgb")
                    Text("HSL").tag("hsl")
                    Text("SwiftUI").tag("swiftui")
                }
                .pickerStyle(.segmented).labelsHidden().controlSize(.small)
            }
        case .speed:
            row("Test length") {
                Picker("", selection: $tools.speedSeconds) {
                    Text("10 s").tag(10)
                    Text("20 s").tag(20)
                    Text("30 s").tag(30)
                }
                .pickerStyle(.segmented).labelsHidden().controlSize(.small).frame(width: 170)
                Spacer()
            }
        case .darkMode:
            settingsLink("Appearance Settings…", "x-apple.systempreferences:com.apple.Appearance-Settings.extension")
        case .dock:
            settingsLink("Dock Settings…", "x-apple.systempreferences:com.apple.Desktop-Settings.extension")
        case .mic:
            settingsLink("Sound Input Settings…", "x-apple.systempreferences:com.apple.Sound-Settings.extension?input")
        case .screensaver:
            settingsLink("Screen Saver Settings…", "x-apple.systempreferences:com.apple.ScreenSaver-Settings.extension")
        case .lock, .sleep:
            settingsLink("Lock Screen Settings…", "x-apple.systempreferences:com.apple.Lock-Screen-Settings.extension")
        case .icons, .eject, .trash, .dns:
            EmptyView()
        case .snap:
            needsAccessibility
            row("Keys") {
                Picker("", selection: $keys.snapKeys) {
                    ForEach(SnapKeys.allCases) { Text($0.label).tag($0) }
                }
                .labelsHidden().controlSize(.small)
            }
            let k = keys.snapKeys.short
            Text("\(k) + ← / →  left or right half\n\(k) + ↑  maximize   ·   \(k) + ↓  restore\n\(k) + Enter  center\n\(k) + Shift + ← / →  move to the other monitor\n\(k) + Shift + ↑ / ↓  top or bottom half")
                .font(.system(size: 11).monospaced()).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        case .appLanguage:
            if keys.appLanguages.isEmpty {
                Text("Switch language in an app and it will be remembered for that app.")
                    .font(.system(size: 11)).foregroundStyle(.secondary)
            } else {
                VStack(spacing: 3) {
                    ForEach(keys.appLanguages.sorted { $0.key < $1.key }, id: \.key) { bundle, lang in
                        HStack {
                            Text(KeyTools.appName(bundle)).font(.system(size: 11)).lineLimit(1)
                            Spacer()
                            Text(Model.shared.languages.first { $0.id == lang }?.name ?? "—")
                                .font(.system(size: 11)).foregroundStyle(.secondary).lineLimit(1)
                            Button { keys.appLanguages[bundle] = nil } label: {
                                Image(systemName: "xmark.circle.fill").foregroundStyle(.tertiary)
                            }
                            .buttonStyle(.plain)
                        }
                    }
                }
                Button("Forget all") { keys.forgetAppLanguages() }.controlSize(.small)
            }
        case .fixLayout:
            needsAccessibility
            Text("Shortcut: ⌥⌘T  (\(KeyNames.option) + \(KeyNames.command) + T). Example: \"sghfh\" typed on the English layout becomes Kurdish, and the keyboard switches to Kurdish.")
                .font(.system(size: 11)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        case .snippets:
            needsAccessibility
            HStack {
                Text("\(keys.snippets.count) snippet\(keys.snippets.count == 1 ? "" : "s")").font(.system(size: 11))
                Spacer()
                Button("Edit snippets…") { Model.shared.onEditSnippets?() }.controlSize(.small)
            }
        case .mouseScroll:
            needsAccessibility
            Text("Turn this on if your mouse wheel scrolls the \"wrong\" way. Only the mouse wheel changes; trackpad and Magic Mouse stay as they are.")
                .font(.system(size: 11)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        case .ctrlZoom:
            needsAccessibility
            Text("Ctrl + wheel up zooms in, wheel down zooms out (it presses ⌘+ / ⌘− for you), in Safari, Chrome, VS Code, Finder, Preview and most apps. ⌘0 resets the zoom in most apps.")
                .font(.system(size: 11)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
        case .terminalKeys:
            needsAccessibility
            if KeyNames.ctrlKeyFlag == .maskCommand {
                Text("In terminals (also the ones inside Claude, VS Code and Cursor): Ctrl+C stops a command, and Ctrl+D, Z, L, R, A, E, U, W, K… send real Control keys. Ctrl+V pastes. The terminal's own shortcuts move to Ctrl+Shift: Ctrl+Shift+C copies, Ctrl+Shift+T new tab, Ctrl+Shift+W close tab, Ctrl+Shift+F find.")
                    .font(.system(size: 11)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            } else {
                Text("Not needed: your Ctrl key isn't swapped with ⌘, so it already works in terminals.")
                    .font(.system(size: 11)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
        case .ocr:
            Text("macOS will ask once to allow Screen Recording for Perch.")
                .font(.system(size: 11)).foregroundStyle(.secondary)
        case .timer:
            row("Minutes") {
                Picker("", selection: $extras.timerMinutes) {
                    ForEach([1, 5, 10, 15, 25, 30, 45, 60, 90], id: \.self) { Text("\($0)").tag($0) }
                }
                .labelsHidden().controlSize(.small).frame(width: 90)
                Spacer()
            }
        case .downloads:
            row("Older than") {
                Picker("", selection: $extras.downloadsDays) {
                    ForEach([7, 14, 30, 60, 90, 180], id: \.self) { Text("\($0) days").tag($0) }
                }
                .labelsHidden().controlSize(.small).frame(width: 110)
                Spacer()
            }
        }
    }

    @ViewBuilder private var needsAccessibility: some View {
        if !tools.axTrusted {
            HStack(spacing: 6) {
                Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(Color.orange)
                Text("Needs Accessibility permission").font(.system(size: 11))
                Spacer()
                Button("Allow…") { ClipboardPopup.requestTrust() }.controlSize(.small)
            }
        }
    }

    private func row<C: View>(_ label: String, @ViewBuilder _ content: () -> C) -> some View {
        HStack(spacing: 8) {
            Text(label).font(.system(size: 11)).frame(width: 74, alignment: .leading)
            content()
        }
    }

    private func settingsLink(_ title: String, _ url: String) -> some View {
        Button(title) { if let u = URL(string: url) { NSWorkspace.shared.open(u) } }
            .buttonStyle(.link).font(.system(size: 11))
    }
}

extension Color {
    init?(hex: String) {
        let h = hex.trimmingCharacters(in: CharacterSet(charactersIn: "#"))
        guard h.count == 6, let v = UInt32(h, radix: 16) else { return nil }
        self.init(red: Double((v >> 16) & 0xff) / 255, green: Double((v >> 8) & 0xff) / 255, blue: Double(v & 0xff) / 255)
    }
}

private func pct(_ v: Double) -> String { "\(Int((v * 100).rounded()))%" }
private func temp(_ v: Double?) -> String { v.map { "\(Int($0.rounded()))°C" } ?? "—" }

// MARK: - Popover root

struct DashboardView: View {
    @ObservedObject var d: Dashboard
    @ObservedObject var lang: Model
    @ObservedObject var tools = Tools.shared
    @ObservedObject var keys = KeyTools.shared
    @ObservedObject var extras = Extras.shared
    var openSettings: () -> Void

    private let columns = [GridItem(.flexible(), spacing: 10), GridItem(.flexible(), spacing: 10)]
    private let tile: CGFloat = 158

    var body: some View {
        VStack(spacing: 0) {
            header.padding(.horizontal, 14).padding(.top, 12).padding(.bottom, 10)
            ScrollView(.vertical, showsIndicators: true) {
                VStack(spacing: 10) {
                    LazyVGrid(columns: columns, spacing: 10) {
                        cpu.frame(height: tile)
                        memory.frame(height: tile)
                        network.frame(height: tile)
                        disk.frame(height: tile)
                        sensors.frame(height: tile)
                        keyboard.frame(height: tile)
                    }
                    quickTools
                    clipboard
                    timeAndClocks
                    notesCard
                    networkDetails
                    if !extras.devices.isEmpty { devicesCard }
                    claude
                    displays
                    audio
                    processes
                }
                .padding(.horizontal, 12)
                .padding(.bottom, 12)
            }
        }
        .frame(width: 410)
        .frame(maxHeight: .infinity, alignment: .top)
    }

    private var header: some View {
        HStack(alignment: .top) {
            VStack(alignment: .leading, spacing: 2) {
                Text(d.hostName).font(.system(size: 14, weight: .bold))
                Text("\(d.chip) · up \(d.uptime)").font(.system(size: 11)).foregroundStyle(.secondary)
            }
            Spacer()
            IconButton(symbol: "gearshape", help: "Settings", action: openSettings)
            IconButton(symbol: "power", help: "Quit Perch") { NSApp.terminate(nil) }
        }
    }

    // MARK: Tiles

    private var cpu: some View {
        Card(title: "CPU", icon: "cpu") {
            Big(text: pct(d.cpuUser + d.cpuSys))
            Small(text: "User \(pct(d.cpuUser)) · Sys \(pct(d.cpuSys))")
            HStack(alignment: .bottom, spacing: 2) {
                ForEach(Array(d.cores.enumerated()), id: \.offset) { _, v in
                    ZStack(alignment: .bottom) {
                        RoundedRectangle(cornerRadius: 1).fill(Color.primary.opacity(0.12))
                        RoundedRectangle(cornerRadius: 1).fill(Color.accentColor)
                            .frame(height: max(1.5, 12 * CGFloat(v)))
                    }
                    .frame(height: 12)
                }
            }
            .padding(.vertical, 2)
            Small(text: "Load " + d.load.map { String(format: "%.2f", $0) }.joined(separator: "  "))
            Sparkline(values: d.cpuHist.values, maxValue: 1, fill: true)
        }
    }

    private var memory: some View {
        Card(title: "Memory", icon: "memorychip") {
            Big(text: "\(fmtBytes(d.mem.used, base: 1024)) / \(fmtBytes(d.mem.total, base: 1024))")
            Bar(value: d.mem.total > 0 ? d.mem.used / d.mem.total : 0,
                color: d.mem.pressure >= 4 ? .red : d.mem.pressure >= 2 ? .orange : .accentColor)
                .padding(.vertical, 2)
            Small(text: "Pressure \(d.mem.pressureText) · Swap \(d.mem.swap < 1_048_576 ? "0 MB" : fmtBytes(d.mem.swap, base: 1024))")
            Small(text: "App \(fmtBytes(d.mem.app, base: 1024)) · Wired \(fmtBytes(d.mem.wired, base: 1024))")
            Sparkline(values: d.memHist.values, maxValue: 1, fill: true)
        }
    }

    private var network: some View {
        Card(title: "Network", icon: "network") {
            HStack(spacing: 4) {
                Image(systemName: "arrow.down").font(.system(size: 14, weight: .bold)).foregroundStyle(Color.accentColor)
                Big(text: fmtRate(d.netDown))
            }
            HStack(spacing: 4) {
                Image(systemName: "arrow.up").font(.system(size: 11, weight: .bold)).foregroundStyle(Color.orange)
                Text(fmtRate(d.netUp)).font(.system(size: 13, weight: .semibold))
            }
            Small(text: d.iface.isEmpty ? "Offline" : "\(d.iface)  \(d.ip)")
            let mx = max(d.downHist.values.max() ?? 0, d.upHist.values.max() ?? 0, 1024)
            ZStack {
                Sparkline(values: d.upHist.values, maxValue: mx, color: .orange)
                Sparkline(values: d.downHist.values, maxValue: mx, fill: true)
            }
        }
    }

    private var disk: some View {
        Card(title: "Disk", icon: "internaldrive") {
            Big(text: "\(fmtBytes(d.diskFree)) free")
            Bar(value: d.diskTotal > 0 ? 1 - d.diskFree / d.diskTotal : 0).padding(.vertical, 2)
            Small(text: "of \(fmtBytes(d.diskTotal, digits: 2))")
            Small(text: "R \(fmtRate(d.diskRead)) · W \(fmtRate(d.diskWrite))")
            let mx = max(d.readHist.values.max() ?? 0, d.writeHist.values.max() ?? 0, 1024)
            ZStack {
                Sparkline(values: d.writeHist.values, maxValue: mx, color: .gray)
                Sparkline(values: d.readHist.values, maxValue: mx)
            }
        }
    }

    private var sensors: some View {
        Card(title: "GPU & Sensors", icon: "thermometer.medium") {
            Big(text: "GPU \(pct(d.gpu))")
            Small(text: "CPU \(temp(d.sensors.cpuTemp)) · GPU \(temp(d.sensors.gpuTemp))")
            Small(text: "Hottest core \(temp(d.sensors.hottest))")
            Small(text: d.sensors.fans.isEmpty ? "No fan" :
                    "Fan " + d.sensors.fans.map { "\(Int($0.rounded())) rpm" }.joined(separator: " · "))
            Sparkline(values: d.gpuHist.values, maxValue: 1, fill: true)
        }
    }

    private var keyboard: some View {
        Card(title: "Keyboard", icon: "keyboard",
             accessory: AnyView(HStack(spacing: 4) {
                IconButton(symbol: "plus.circle", help: "Add or remove languages") { lang.manageLanguages() }
                Toggle("", isOn: $lang.enabled).toggleStyle(.switch).controlSize(.mini).labelsHidden()
                    .help("Switch language with \(lang.mode.rawValue)")
             })) {
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                Big(text: lang.current?.short ?? "—")
                Text(lang.current?.name ?? "").font(.system(size: 11)).foregroundStyle(.secondary).lineLimit(1)
            }
            Small(text: lang.enabled ? "Tap \(lang.mode.rawValue) to switch" : "Shortcut off")
            if !lang.permission {
                Button { lang.openPermissionSettings() } label: {
                    Label("Allow Input Monitoring", systemImage: "exclamationmark.triangle.fill")
                        .font(.system(size: 10, weight: .semibold)).foregroundStyle(Color.orange)
                }
                .buttonStyle(.plain)
            }
            Spacer(minLength: 0)
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 5) {
                    ForEach(lang.languages) { l in
                        let on = l.id == lang.currentID
                        Button { lang.select(l) } label: {
                            Text(l.short)
                                .font(.system(size: 11, weight: .bold, design: .rounded))
                                .frame(minWidth: 30).frame(height: 24)
                                .background(RoundedRectangle(cornerRadius: 6)
                                    .fill(on ? Color.accentColor : Color.primary.opacity(0.1)))
                                .foregroundStyle(on ? Color.white : Color.primary)
                        }
                        .buttonStyle(.plain)
                        .help(l.name)
                    }
                }
            }
        }
    }

    // MARK: Wide cards

    private var quickTools: some View {
        Card(title: "Quick Tools", icon: "square.grid.2x2",
             accessory: AnyView(
                Button(tools.editing ? "Done" : "Edit") {
                    tools.editing.toggle()
                    if !tools.editing { tools.selected = nil }
                }
                .buttonStyle(.plain).font(.system(size: 11, weight: .semibold))
                .foregroundStyle(tools.editing ? Color.accentColor : Color.secondary)
                .help("Change tool settings and choose which tools to show"))) {
            if tools.editing {
                Small(text: "Tap a tool to change its settings · tap the eye to show or hide it")
            }
            let kinds = ToolKind.allCases.filter {
                ($0 != .nightShift || tools.nightShiftSupported) && (tools.editing || !tools.isHidden($0))
            }
            LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 6), count: 4), spacing: 6) {
                ForEach(kinds) { k in tile(k) }
            }
            if let k = tools.selected {
                ToolSettings(kind: k, tools: tools)
                    .transition(.opacity)
            }
            if tools.speedRunning || tools.speedResult != nil {
                HStack(spacing: 6) {
                    if tools.speedRunning { ProgressView().controlSize(.mini) }
                    Small(text: tools.speedRunning ? "Measuring internet speed (about \(tools.speedSeconds) s)…" : "Internet: \(tools.speedResult ?? "")")
                }
                .padding(.top, 2)
            }
        }
    }

    private func tile(_ k: ToolKind) -> some View {
        let hiddenNow = tools.isHidden(k)
        var title = k.title
        var symbol = k.symbol
        var swatch: String?
        switch k {
        case .keepAwake: if let left = tools.awakeLeft { title = left }
        case .mic: if tools.micMuted { symbol = "mic.slash.fill" }
        case .color: if let c = tools.lastColor { title = c; swatch = c }
        case .speed: if tools.speedRunning { title = "Testing…" }
        case .timer: if extras.timerRunning { title = extras.timerLeft }
        case .ocr: if extras.ocrBusy { title = "Select…" }
        default: break
        }
        let needsFullScreen: Set<ToolKind> = [.color, .lock, .sleep, .screensaver, .ocr, .trash, .downloads, .dns]
        return ToolTile(symbol: symbol, title: title, on: tools.isOn(k), swatch: swatch,
                        selected: tools.selected == k, dimmed: tools.editing && hiddenNow) {
            if tools.editing {
                tools.edit(k)
            } else if needsFullScreen.contains(k) {
                closeThen { tools.perform(k) }
            } else {
                tools.perform(k)
            }
        }
        .overlay(alignment: .topTrailing) {
            if tools.editing {
                Button { tools.setHidden(k, !hiddenNow) } label: {
                    Image(systemName: hiddenNow ? "eye.slash.circle.fill" : "eye.circle.fill")
                        .font(.system(size: 13))
                        .foregroundStyle(hiddenNow ? Color.secondary : Color.accentColor)
                }
                .buttonStyle(.plain)
                .help(hiddenNow ? "Show \(k.title)" : "Hide \(k.title)")
                .offset(x: -6, y: 0)
            }
        }
        .contextMenu {
            Button("\(k.title) Settings…") { tools.editing = true; tools.selected = k }
            Button(hiddenNow ? "Show in Quick Tools" : "Hide from Quick Tools") { tools.setHidden(k, !hiddenNow) }
        }
    }

    private var clipboard: some View {
        Card(title: "Clipboard", icon: "doc.on.clipboard",
             accessory: AnyView(HStack(spacing: 6) {
                if tools.clipboardOn && tools.clipShortcut != .off {
                    Button {
                        closeThen { ClipboardPopup.shared.show() }
                    } label: {
                        Text(tools.clipShortcut.windowsLabel).font(.system(size: 10, weight: .semibold))
                            .padding(.horizontal, 5).padding(.vertical, 1)
                            .background(RoundedRectangle(cornerRadius: 4).stroke(Color.secondary.opacity(0.5)))
                    }
                    .buttonStyle(.plain).foregroundStyle(.secondary)
                    .help("Open clipboard history anywhere with \(tools.clipShortcut.label) (\(tools.clipShortcut.windowsLabel))")
                }
                Toggle("", isOn: $tools.clipboardOn).toggleStyle(.switch).controlSize(.mini).labelsHidden()
                    .help("Keep clipboard history")
             })) {
            if tools.clipboardOn && !tools.axTrusted {
                HStack(spacing: 6) {
                    Image(systemName: "exclamationmark.triangle.fill").font(.system(size: 10)).foregroundStyle(Color.orange)
                    Text("Allow Accessibility so \(tools.clipShortcut.windowsLabel) opens this list").font(.system(size: 11))
                        .foregroundStyle(Color.orange).lineLimit(1).minimumScaleFactor(0.8)
                    Spacer(minLength: 0)
                    Button("Allow…") { ClipboardPopup.requestTrust() }.controlSize(.mini)
                }
            }
            if !tools.clipboardOn {
                Small(text: "History is off")
            } else if tools.clips.isEmpty {
                Small(text: "Copied text and screenshots appear here. Press \(tools.clipShortcut.windowsLabel) anywhere to paste from history.")
            } else {
                VStack(spacing: 2) {
                    ForEach(tools.clips.prefix(5)) { c in
                        Button { tools.copy(c) } label: {
                            HStack(spacing: 5) {
                                if c.pinned { Image(systemName: "pin.fill").font(.system(size: 8)).foregroundStyle(.secondary) }
                                if let f = c.imageFile, let img = ClipStore.image(f) {
                                    Image(nsImage: img).resizable().aspectRatio(contentMode: .fill)
                                        .frame(width: 28, height: 16).clipShape(RoundedRectangle(cornerRadius: 3))
                                }
                                Text(c.isImage ? c.label : c.text.replacingOccurrences(of: "\n", with: " ").trimmingCharacters(in: .whitespaces))
                                    .font(.system(size: 12)).lineLimit(1).truncationMode(.tail)
                                Spacer()
                                Text(c.date, style: .relative).font(.system(size: 10)).foregroundStyle(.tertiary)
                            }
                            .padding(.vertical, 3).padding(.horizontal, 6)
                            .background(RoundedRectangle(cornerRadius: 6).fill(Color.primary.opacity(0.04)))
                            .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                        .help(c.isImage ? c.label : String(c.text.prefix(400)))
                    }
                    HStack {
                        Small(text: "\(tools.clips.count) saved · press \(tools.clipShortcut.windowsLabel) to open all")
                        Spacer()
                        Button("Clear") { tools.clearClips() }.buttonStyle(.plain).font(.system(size: 11)).foregroundStyle(.secondary)
                    }
                    .padding(.top, 2)
                }
            }
        }
    }

    /// Closes the dashboard first, for tools that need the whole screen (color picker, lock, sleep).
    private func closeThen(_ action: @escaping () -> Void) {
        NSApp.keyWindow?.close()
        for w in NSApp.windows where w is DashboardPanel { w.close() }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.25, execute: action)
    }

    private var timeAndClocks: some View {
        Card(title: "Timer & Clocks", icon: "clock",
             accessory: AnyView(
                Menu {
                    ForEach(Extras.cities, id: \.0) { name, zone in
                        Button(name) { extras.addClock(zone) }
                    }
                } label: { Image(systemName: "plus") }
                .menuStyle(.borderlessButton).fixedSize().help("Add a city"))) {
            HStack(spacing: 8) {
                Image(systemName: "timer").foregroundStyle(extras.timerRunning ? Color.accentColor : .secondary)
                if extras.timerRunning {
                    Text(extras.timerLeft).font(.system(size: 17, weight: .bold).monospacedDigit())
                    Spacer()
                    Button("Stop") { extras.toggleTimer() }.controlSize(.small)
                } else {
                    ForEach([5, 15, 25, 45], id: \.self) { m in
                        Button("\(m)m") { extras.timerMinutes = m; extras.toggleTimer() }.controlSize(.small)
                    }
                    Spacer()
                }
            }
            if !extras.clocks.isEmpty {
                TimelineView(.periodic(from: .now, by: 30)) { ctx in
                    LazyVGrid(columns: [GridItem(.flexible()), GridItem(.flexible()), GridItem(.flexible())], spacing: 6) {
                        ForEach(extras.clocks, id: \.self) { zone in
                            let tz = TimeZone(identifier: zone) ?? .current
                            VStack(spacing: 1) {
                                Text(ctx.date.formatted(Date.FormatStyle(date: .omitted, time: .shortened, timeZone: tz)))
                                    .font(.system(size: 14, weight: .semibold).monospacedDigit())
                                Text(Extras.cityName(zone)).font(.system(size: 10)).foregroundStyle(.secondary).lineLimit(1)
                            }
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 4)
                            .background(RoundedRectangle(cornerRadius: 7).fill(Color.primary.opacity(0.05)))
                            .contextMenu { Button("Remove \(Extras.cityName(zone))") { extras.removeClock(zone) } }
                        }
                    }
                }
            }
        }
    }

    private var notesCard: some View {
        Card(title: "Notes", icon: "note.text") {
            ZStack(alignment: .topLeading) {
                if extras.notes.isEmpty {
                    Text("Jot something down… (saved automatically)")
                        .font(.system(size: 12)).foregroundStyle(.tertiary).padding(.top, 1).padding(.leading, 5)
                }
                TextEditor(text: $extras.notes)
                    .font(.system(size: 12))
                    .scrollContentBackground(.hidden)
                    .frame(height: 70)
            }
        }
    }

    private var networkDetails: some View {
        Card(title: "Network Details", icon: "wifi") {
            Grid(alignment: .leading, horizontalSpacing: 10, verticalSpacing: 4) {
                GridRow {
                    Small(text: "Local IP")
                    Text(d.ip.isEmpty ? "—" : d.ip).font(.system(size: 12).monospacedDigit()).textSelection(.enabled)
                }
                GridRow {
                    Small(text: "Router")
                    Text(extras.router.isEmpty ? "—" : extras.router).font(.system(size: 12).monospacedDigit()).textSelection(.enabled)
                }
                GridRow {
                    Small(text: "DNS")
                    Text(extras.dns.isEmpty ? "—" : extras.dns.prefix(2).joined(separator: ", "))
                        .font(.system(size: 12).monospacedDigit()).lineLimit(1).textSelection(.enabled)
                }
                GridRow {
                    Small(text: "Public IP")
                    HStack {
                        if let ip = extras.publicIP {
                            Text(ip).font(.system(size: 12).monospacedDigit()).textSelection(.enabled)
                        } else {
                            Button("Show") { extras.fetchPublicIP() }.controlSize(.small)
                                .help("Asks api.ipify.org which address the internet sees")
                        }
                    }
                }
                GridRow {
                    Small(text: "Ping")
                    HStack {
                        if extras.pinging { ProgressView().controlSize(.mini) }
                        if let p = extras.ping { Text(p).font(.system(size: 12)).lineLimit(1) }
                        Button(extras.ping == nil ? "Test" : "Again") { extras.runPing() }
                            .controlSize(.small).disabled(extras.pinging)
                    }
                }
            }
        }
    }

    private var devicesCard: some View {
        Card(title: "Bluetooth Batteries", icon: "battery.75percent") {
            ForEach(extras.devices) { dev in
                HStack {
                    Image(systemName: KeyTools.deviceSymbol(dev.kind)).foregroundStyle(.secondary).frame(width: 18)
                    Text(dev.id).font(.system(size: 12)).lineLimit(1)
                    Spacer()
                    ForEach(Array(dev.levels.enumerated()), id: \.offset) { _, l in
                        HStack(spacing: 3) {
                            if !l.0.isEmpty { Text(l.0).font(.system(size: 10)).foregroundStyle(.secondary) }
                            Text("\(l.1)%").font(.system(size: 12).monospacedDigit())
                                .foregroundStyle(l.1 <= 20 ? Color.red : Color.primary)
                        }
                    }
                }
            }
        }
    }

    private var claude: some View {
        Card(title: "Claude Code", icon: "sparkle") {
            if !d.claude.available {
                Small(text: "No Claude Code usage found on this Mac")
            } else {
                HStack(alignment: .bottom, spacing: 12) {
                    VStack(alignment: .leading, spacing: 3) {
                        Small(text: "Today")
                        Big(text: "\(fmtTokens(d.claude.today.total)) tokens")
                        Small(text: "In \(fmtTokens(d.claude.today.input + d.claude.today.cacheWrite)) · Out \(fmtTokens(d.claude.today.output)) · Cache \(fmtTokens(d.claude.today.cacheRead))")
                        Small(text: d.claude.models.prefix(2).map { "\($0.name) \(pct($0.share))" }.joined(separator: " · "))
                    }
                    Spacer(minLength: 0)
                    VStack(alignment: .trailing, spacing: 4) {
                        HStack(alignment: .bottom, spacing: 4) {
                            let mx = max(d.claude.days.max() ?? 0, 1)
                            ForEach(0..<7, id: \.self) { i in
                                RoundedRectangle(cornerRadius: 2)
                                    .fill(Color.accentColor.opacity(i == 6 ? 1 : 0.5))
                                    .frame(width: 13, height: max(2, 44 * CGFloat(d.claude.days[i] / mx)))
                                    .help(fmtTokens(d.claude.days[i]))
                            }
                        }
                        .frame(height: 44, alignment: .bottom)
                        Small(text: "7 days · \(fmtTokens(d.claude.weekTotal))")
                    }
                }
            }
        }
    }

    private var displays: some View {
        Card(title: "Displays", icon: "display") {
            if d.displays.isEmpty { Small(text: "No displays") }
            ForEach(Array(d.displays.enumerated()), id: \.element.id) { idx, s in
                if idx > 0 { Divider().padding(.vertical, 2) }
                VStack(alignment: .leading, spacing: 6) {
                    HStack {
                        Image(systemName: s.builtin ? "laptopcomputer" : "display").foregroundStyle(.secondary)
                        Text(s.name).font(.system(size: 12, weight: .semibold)).lineLimit(1)
                        Spacer()
                        if s.canInput {
                            Menu {
                                ForEach(MonitorInputs.all, id: \.0) { v, name in
                                    Button { d.setInput(s.id, v) } label: {
                                        if v == s.input { Label(name, systemImage: "checkmark") } else { Text(name) }
                                    }
                                }
                            } label: {
                                Text(MonitorInputs.name(s.input)).font(.system(size: 11))
                            }
                            .menuStyle(.borderlessButton)
                            .fixedSize()
                            .help("Switch this monitor's input")
                        }
                        if s.modes.count > 1 {
                            Menu {
                                ForEach(s.modes) { m in
                                    Button { d.setMode(s.id, m) } label: {
                                        if m.id == s.currentMode { Label(m.label, systemImage: "checkmark") } else { Text(m.label) }
                                    }
                                }
                            } label: {
                                Text(s.modes.first { $0.id == s.currentMode }?.label ?? "Resolution")
                                    .font(.system(size: 11))
                            }
                            .menuStyle(.borderlessButton)
                            .fixedSize()
                        }
                    }
                    HStack(spacing: 8) {
                        Image(systemName: "sun.min").font(.system(size: 11)).foregroundStyle(.secondary)
                        if s.canBrightness {
                            Slider(value: Binding(get: { s.brightness }, set: { d.setBrightness(s.id, $0) }), in: 0...1)
                                .controlSize(.small)
                            Text(pct(s.brightness)).font(.system(size: 11).monospacedDigit())
                                .foregroundStyle(.secondary).frame(width: 34, alignment: .trailing)
                        } else {
                            Small(text: s.brightnessKnown ? "Brightness control not supported" : "Connecting…")
                            Spacer()
                        }
                    }
                    HStack(spacing: 8) {
                        Image(systemName: "circle.lefthalf.filled").font(.system(size: 11)).foregroundStyle(.secondary)
                        Text("Reduce White Point").font(.system(size: 12))
                        Spacer()
                        Toggle("", isOn: Binding(get: { s.reduceWhite }, set: { d.setReduceWhite(s.id, $0) }))
                            .toggleStyle(.switch).controlSize(.mini).labelsHidden()
                    }
                    if s.reduceWhite {
                        HStack(spacing: 8) {
                            Color.clear.frame(width: 11, height: 1)
                            Text("Strength").font(.system(size: 11)).foregroundStyle(.secondary)
                            Slider(value: Binding(get: { s.whiteStrength }, set: { d.setWhiteStrength(s.id, $0) }), in: 0.1...0.6)
                                .controlSize(.small)
                            Text("\(Int(s.whiteStrength * 100))%").font(.system(size: 11).monospacedDigit())
                                .foregroundStyle(.secondary).frame(width: 34, alignment: .trailing)
                        }
                    }
                }
            }
        }
    }

    private var audio: some View {
        Card(title: "Audio", icon: "speaker.wave.2",
             accessory: AnyView(
                Menu {
                    ForEach(d.outputs) { o in
                        Button { d.selectOutput(o.id) } label: {
                            if o.id == d.outputID { Label(o.name, systemImage: "checkmark") } else { Text(o.name) }
                        }
                    }
                } label: {
                    Text(d.outputs.first { $0.id == d.outputID }?.name ?? "Output").font(.system(size: 11))
                }
                .menuStyle(.borderlessButton).fixedSize())) {
            HStack(spacing: 8) {
                Text("Output").font(.system(size: 12))
                Spacer()
                Image(systemName: d.muted || d.volume == 0 ? "speaker.slash.fill" : "speaker.wave.2.fill")
                    .font(.system(size: 11)).foregroundStyle(.secondary).frame(width: 18)
                if d.volumeSettable {
                    Slider(value: Binding(get: { d.volume }, set: { d.setVolume($0) }), in: 0...1)
                        .controlSize(.small).frame(width: 190)
                    Text(pct(d.volume)).font(.system(size: 11).monospacedDigit()).foregroundStyle(.secondary)
                        .frame(width: 34, alignment: .trailing)
                } else {
                    Small(text: "Volume set on the device")
                }
            }
            if d.playing.isEmpty {
                Small(text: "No apps are playing sound").frame(maxWidth: .infinity).padding(.top, 2)
            } else {
                HStack(spacing: 6) {
                    Small(text: "Playing:")
                    ForEach(d.playing, id: \.processIdentifier) { app in
                        HStack(spacing: 3) {
                            if let icon = app.icon { Image(nsImage: icon).resizable().frame(width: 14, height: 14) }
                            Text(app.localizedName ?? "").font(.system(size: 11))
                        }
                    }
                    Spacer(minLength: 0)
                }
            }
        }
    }

    private var processes: some View {
        Card(title: "Top processes", icon: "list.bullet",
             accessory: AnyView(
                Picker("", selection: $d.procsByMemory) {
                    Text("CPU").tag(false)
                    Text("Memory").tag(true)
                }
                .pickerStyle(.segmented).labelsHidden().controlSize(.mini).frame(width: 120))) {
            VStack(spacing: 4) {
                ForEach(d.procs) { p in
                    HStack(spacing: 8) {
                        Group {
                            if let icon = p.icon { Image(nsImage: icon).resizable() }
                            else { Image(systemName: "gearshape.2").resizable().scaledToFit().foregroundStyle(.secondary).padding(1) }
                        }
                        .frame(width: 16, height: 16)
                        Text(p.name).font(.system(size: 12)).lineLimit(1)
                        Spacer()
                        Text(d.procsByMemory ? fmtBytes(p.mem, base: 1024) : String(format: "%.1f%%", p.cpu))
                            .font(.system(size: 12).monospacedDigit()).foregroundStyle(.secondary)
                        if p.id != ProcessInfo.processInfo.processIdentifier {
                            Button { d.quit(p) } label: {
                                Image(systemName: "xmark.circle.fill").foregroundStyle(.tertiary)
                            }
                            .buttonStyle(.plain)
                            .help("Quit \(p.name)")
                        } else {
                            Color.clear.frame(width: 13, height: 13)
                        }
                    }
                }
            }
            .padding(.top, 2)
        }
    }
}
