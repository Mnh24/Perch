// Hardware — SMC sensors (temperatures, fan), display brightness & resolution, audio output.

import Foundation
import IOKit
import CoreGraphics
import CoreAudio
import AudioToolbox
import AppKit

// MARK: - SMC (temperatures and fans)

private typealias B32 = (UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8,
                         UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8, UInt8)

private struct SMCParam {   // matches the 80-byte SMCKeyData_t the AppleSMC driver expects
    struct Vers { var major: UInt8 = 0, minor: UInt8 = 0, build: UInt8 = 0, reserved: UInt8 = 0, release: UInt16 = 0 }
    struct PLimit { var version: UInt16 = 0, length: UInt16 = 0, cpu: UInt32 = 0, gpu: UInt32 = 0, mem: UInt32 = 0 }
    struct KeyInfo { var dataSize: UInt32 = 0, dataType: UInt32 = 0, attributes: UInt8 = 0, p1: UInt8 = 0, p2: UInt8 = 0, p3: UInt8 = 0 }
    var key: UInt32 = 0
    var vers = Vers()
    var pLimit = PLimit()
    var keyInfo = KeyInfo()
    var result: UInt8 = 0, status: UInt8 = 0, data8: UInt8 = 0
    var data32: UInt32 = 0
    var bytes: B32 = (0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)
}

struct Sensors {
    var cpuTemp: Double?
    var gpuTemp: Double?
    var hottest: Double?
    var fans: [Double] = []
}

final class SMC {
    private var conn: io_connect_t = 0
    private var cpuKeys: [(UInt32, SMCParam.KeyInfo)] = []
    private var gpuKeys: [(UInt32, SMCParam.KeyInfo)] = []
    private var fanKeys: [(UInt32, SMCParam.KeyInfo)] = []

    init() {
        let svc = IOServiceGetMatchingService(kIOMainPortDefault, IOServiceMatching("AppleSMC"))
        guard svc != 0 else { return }
        defer { IOObjectRelease(svc) }
        guard IOServiceOpen(svc, mach_task_self_, 0, &conn) == KERN_SUCCESS else { conn = 0; return }
        discoverKeys()
    }

    deinit { if conn != 0 { IOServiceClose(conn) } }

    private func call(_ p: inout SMCParam) -> Bool {
        var out = SMCParam()
        var size = MemoryLayout<SMCParam>.stride
        let r = IOConnectCallStructMethod(conn, 2, &p, MemoryLayout<SMCParam>.stride, &out, &size)
        p = out
        return r == KERN_SUCCESS && out.result == 0
    }

    private static func code(_ s: String) -> UInt32 { s.utf8.reduce(0) { $0 << 8 | UInt32($1) } }
    private static func name(_ v: UInt32) -> String {
        String(bytes: [24, 16, 8, 0].map { UInt8((v >> $0) & 0xff) }, encoding: .ascii) ?? ""
    }

    private func keyInfo(_ key: UInt32) -> SMCParam.KeyInfo? {
        var p = SMCParam()
        p.key = key
        p.data8 = 9
        return call(&p) ? p.keyInfo : nil
    }

    private func readBytes(_ key: UInt32, _ info: SMCParam.KeyInfo) -> [UInt8]? {
        var p = SMCParam()
        p.key = key
        p.keyInfo.dataSize = info.dataSize
        p.data8 = 5
        guard call(&p) else { return nil }
        return withUnsafeBytes(of: p.bytes) { Array($0.prefix(Int(min(info.dataSize, 32)))) }
    }

    private func value(_ key: UInt32, _ info: SMCParam.KeyInfo) -> Double? {
        guard let b = readBytes(key, info) else { return nil }
        switch SMC.name(info.dataType) {
        case "flt " where b.count >= 4: return Double(b.withUnsafeBytes { $0.loadUnaligned(as: Float.self) })
        case "fpe2" where b.count >= 2: return Double(UInt16(b[0]) << 8 | UInt16(b[1])) / 4
        case "sp78" where b.count >= 2: return Double(Int16(bitPattern: UInt16(b[0]) << 8 | UInt16(b[1]))) / 256
        case "ui8 " where b.count >= 1: return Double(b[0])
        case "ui16" where b.count >= 2: return Double(UInt16(b[0]) << 8 | UInt16(b[1]))
        default: return nil
        }
    }

    private func discoverKeys() {
        guard let ki = keyInfo(SMC.code("#KEY")), let b = readBytes(SMC.code("#KEY"), ki) else { return }
        let count = b.prefix(4).reduce(0) { $0 << 8 | Int($1) }
        for i in 0..<count {
            var p = SMCParam()
            p.data8 = 8
            p.data32 = UInt32(i)
            guard call(&p) else { continue }
            let key = p.key
            let n = SMC.name(key)
            guard n.hasPrefix("T") || n.hasPrefix("F"), let info = keyInfo(key) else { continue }
            if n.hasPrefix("Tp") || n.hasPrefix("Te") || n.hasPrefix("TC") && n.count == 4 && n.hasSuffix("c") {
                cpuKeys.append((key, info))
            } else if n.hasPrefix("Tg") || n.hasPrefix("TG") {
                gpuKeys.append((key, info))
            } else if n.hasPrefix("F"), n.hasSuffix("Ac"), n.count == 4, n.dropFirst().first?.isNumber == true {
                fanKeys.append((key, info))
            }
        }
    }

    func read() -> Sensors {
        guard conn != 0 else { return Sensors() }
        func temps(_ keys: [(UInt32, SMCParam.KeyInfo)]) -> [Double] {
            keys.compactMap { value($0.0, $0.1) }.filter { $0 > 10 && $0 < 125 }
        }
        let cpu = temps(cpuKeys), gpu = temps(gpuKeys)
        var s = Sensors()
        if !cpu.isEmpty { s.cpuTemp = cpu.reduce(0, +) / Double(cpu.count); s.hottest = cpu.max() }
        if !gpu.isEmpty { s.gpuTemp = gpu.reduce(0, +) / Double(gpu.count) }
        s.fans = fanKeys.compactMap { value($0.0, $0.1) }.filter { $0 >= 0 && $0 < 20000 }
        return s
    }
}

// MARK: - Display brightness (DDC/CI for external monitors, DisplayServices for built-in)

private let ioKitHandle = dlopen("/System/Library/Frameworks/IOKit.framework/IOKit", RTLD_NOW)
private let coreDisplayHandle = dlopen("/System/Library/Frameworks/CoreDisplay.framework/CoreDisplay", RTLD_NOW)
private let displayServicesHandle = dlopen("/System/Library/PrivateFrameworks/DisplayServices.framework/DisplayServices", RTLD_NOW)

private func sym<T>(_ h: UnsafeMutableRawPointer?, _ name: String, _: T.Type) -> T? {
    guard let h, let p = dlsym(h, name) else { return nil }
    return unsafeBitCast(p, to: T.self)
}

private typealias AVCreateFn = @convention(c) (CFAllocator?, io_service_t) -> Unmanaged<CFTypeRef>?
private typealias AVIOFn = @convention(c) (CFTypeRef, UInt32, UInt32, UnsafeMutableRawPointer, UInt32) -> IOReturn
private typealias InfoDictFn = @convention(c) (UInt32) -> Unmanaged<CFDictionary>?
private typealias DSGetFn = @convention(c) (UInt32, UnsafeMutablePointer<Float>) -> Int32
private typealias DSSetFn = @convention(c) (UInt32, Float) -> Int32

private let avCreate = sym(ioKitHandle, "IOAVServiceCreateWithService", AVCreateFn.self)
private let avRead = sym(ioKitHandle, "IOAVServiceReadI2C", AVIOFn.self)
private let avWrite = sym(ioKitHandle, "IOAVServiceWriteI2C", AVIOFn.self)
private let displayInfoDict = sym(coreDisplayHandle, "CoreDisplay_DisplayCreateInfoDictionary", InfoDictFn.self)
private let dsGetBrightness = sym(displayServicesHandle, "DisplayServicesGetBrightness", DSGetFn.self)
private let dsSetBrightness = sym(displayServicesHandle, "DisplayServicesSetBrightness", DSSetFn.self)

final class DDCLink {
    private let service: CFTypeRef
    private let queue = DispatchQueue(label: "ddc")
    private let lock = NSLock()
    private var pending: Int?
    private var busy = false

    private init(_ s: CFTypeRef) { service = s }

    /// Finds the DDC channel for a display: framebuffer ".../dispext1@…" pairs with ".../dcpext1@…/DCPAVServiceProxy".
    static func forDisplay(_ id: CGDirectDisplayID) -> DDCLink? {
        guard let avCreate, avRead != nil, avWrite != nil, let displayInfoDict,
              let info = displayInfoDict(id)?.takeRetainedValue() as? [String: Any],
              let location = info["IODisplayLocation"] as? String else { return nil }
        let parts = location.components(separatedBy: "/")
        guard parts.count >= 2 else { return nil }
        let fb = parts[parts.count - 2].components(separatedBy: "@")[0]
        let dcp = fb == "disp0" ? "dcp" : fb.replacingOccurrences(of: "disp", with: "dcp")

        var it: io_iterator_t = 0
        guard IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("DCPAVServiceProxy"), &it) == KERN_SUCCESS
        else { return nil }
        defer { IOObjectRelease(it) }
        while case let s = IOIteratorNext(it), s != 0 {
            defer { IOObjectRelease(s) }
            var buf = [CChar](repeating: 0, count: 1024)
            IORegistryEntryGetPath(s, kIOServicePlane, &buf)
            let loc = IORegistryEntryCreateCFProperty(s, "Location" as CFString, kCFAllocatorDefault, 0)?
                .takeRetainedValue() as? String
            if String(cString: buf).contains("/\(dcp)@"), loc != "Embedded",
               let svc = avCreate(kCFAllocatorDefault, s)?.takeRetainedValue() {
                return DDCLink(svc)
            }
        }
        return nil
    }

    private func send(_ payload: [UInt8]) -> Bool {
        guard let avWrite else { return false }
        var packet = [UInt8(0x80 | payload.count)] + payload
        packet.append(packet.reduce(0x6E ^ 0x51) { $0 ^ $1 })
        return avWrite(service, 0x37, 0x51, &packet, UInt32(packet.count)) == kIOReturnSuccess
    }

    /// Reads a VCP feature (blocking, call off the main thread).
    func read(_ vcp: UInt8) -> (current: Int, max: Int)? {
        guard let avRead else { return nil }
        for _ in 0..<4 {
            guard send([0x01, vcp]) else { usleep(30_000); continue }
            usleep(50_000)
            var reply = [UInt8](repeating: 0, count: 12)
            if avRead(service, 0x37, 0x51, &reply, 12) == kIOReturnSuccess,
               reply[2] == 0x02, reply[3] == 0x00, reply[4] == vcp {
                let mx = Int(reply[6]) << 8 | Int(reply[7])
                let cur = Int(reply[8]) << 8 | Int(reply[9])
                if mx > 0 { return (cur, mx) }
            }
            usleep(30_000)
        }
        return nil
    }

    /// Sets a VCP value; rapid calls (slider drags) are coalesced so only the latest value is sent.
    func write(_ vcp: UInt8, _ value: Int) {
        lock.lock()
        pending = value
        let start = !busy
        busy = true
        lock.unlock()
        guard start else { return }
        queue.async { [self] in
            while true {
                lock.lock()
                guard let v = pending else { busy = false; lock.unlock(); return }
                pending = nil
                lock.unlock()
                let payload: [UInt8] = [0x03, vcp, UInt8((v >> 8) & 0xff), UInt8(v & 0xff)]
                _ = send(payload)
                usleep(20_000)
                _ = send(payload)
                usleep(30_000)
            }
        }
    }
}

struct ModeOption: Identifiable, Equatable {
    let id: String
    let label: String
    let mode: CGDisplayMode
    static func == (a: ModeOption, b: ModeOption) -> Bool { a.id == b.id }
}

struct DisplayState: Identifiable {
    let id: CGDirectDisplayID
    var name: String
    var key: String        // stable per-screen id (UUID): identical monitors share a name/model/serial
    var builtin: Bool
    var whiteStrength = 0.25
    var brightness: Double = 1
    var brightnessKnown = false
    var maxValue = 100
    var canBrightness = false
    var modes: [ModeOption] = []
    var currentMode = ""
    var reduceWhite = false
    var input: Int?        // DDC input source (VCP 0x60), if the monitor reports it
    var canInput = false
}

enum MonitorInputs {
    static let all: [(Int, String)] = [(0x11, "HDMI 1"), (0x12, "HDMI 2"), (0x0F, "DisplayPort 1"), (0x10, "DisplayPort 2"),
                                       (0x1B, "USB-C"), (0x01, "VGA")]
    static func name(_ v: Int?) -> String { v.flatMap { v in all.first { $0.0 == v }?.1 } ?? "Input" }
}

enum Displays {
    static func modeID(_ m: CGDisplayMode) -> String { "\(m.width)x\(m.height)@\(m.pixelWidth)" }

    static func modes(for id: CGDirectDisplayID) -> [ModeOption] {
        let opts = [kCGDisplayShowDuplicateLowResolutionModes: kCFBooleanTrue] as CFDictionary
        guard let all = CGDisplayCopyAllDisplayModes(id, opts) as? [CGDisplayMode] else { return [] }
        var best: [String: CGDisplayMode] = [:]
        for m in all where m.isUsableForDesktopGUI() {
            let key = modeID(m)
            if let b = best[key], b.refreshRate >= m.refreshRate { continue }
            best[key] = m
        }
        return best.values
            .sorted { ($0.width, $0.pixelWidth) > ($1.width, $1.pixelWidth) }
            .map { m in
                let hi = m.pixelWidth > m.width ? "  HiDPI" : ""
                return ModeOption(id: modeID(m), label: "\(m.width) × \(m.height)\(hi)", mode: m)
            }
    }

    static func list() -> [DisplayState] {
        var ids = [CGDirectDisplayID](repeating: 0, count: 16)
        var n: UInt32 = 0
        CGGetOnlineDisplayList(16, &ids, &n)
        return ids.prefix(Int(n)).compactMap { id in
            if CGDisplayIsInMirrorSet(id) != 0 && CGDisplayMirrorsDisplay(id) != 0 { return nil }
            let screen = NSScreen.screens.first {
                ($0.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber)?.uint32Value == id
            }
            let uuid = CGDisplayCreateUUIDFromDisplayID(id)?.takeRetainedValue()
            let key = uuid.flatMap { CFUUIDCreateString(nil, $0) as String? } ?? "id-\(id)"
            var d = DisplayState(id: id, name: screen?.localizedName ?? "Display \(id)", key: key,
                                 builtin: CGDisplayIsBuiltin(id) != 0)
            d.modes = modes(for: id)
            if let cur = CGDisplayCopyDisplayMode(id) { d.currentMode = modeID(cur) }
            if d.builtin, let dsGetBrightness {
                var b: Float = 0
                if dsGetBrightness(id, &b) == 0 { d.brightness = Double(b); d.brightnessKnown = true; d.canBrightness = true }
            }
            return d
        }
        .sorted { ($0.builtin ? 0 : 1, $0.name) < ($1.builtin ? 0 : 1, $1.name) }
    }

    static func setMode(_ m: CGDisplayMode, on id: CGDirectDisplayID) {
        var cfg: CGDisplayConfigRef?
        guard CGBeginDisplayConfiguration(&cfg) == .success else { return }
        CGConfigureDisplayWithDisplayMode(cfg, id, m, nil)
        CGCompleteDisplayConfiguration(cfg, .permanently)
    }

    /// "Reduce White Point": lowers the top of the display's colour curve, so whites look dimmer
    /// without touching the backlight. macOS undoes it automatically when the app quits.
    static func applyWhitePoints(_ displays: [DisplayState], reset: Bool) {
        if reset { CGDisplayRestoreColorSyncSettings() }
        for d in displays where d.reduceWhite {
            let top = Float(max(0.3, 1 - d.whiteStrength))
            CGSetDisplayTransferByFormula(d.id, 0, top, 1, 0, top, 1, 0, top, 1)
        }
    }

    static func setBuiltinBrightness(_ v: Double, _ id: CGDirectDisplayID) {
        _ = dsSetBrightness?(id, Float(v))
    }
}

// MARK: - Audio output

struct AudioDevice: Identifiable, Hashable {
    let id: AudioObjectID
    let name: String
}

enum Audio {
    private static func addr(_ sel: AudioObjectPropertySelector,
                             _ scope: AudioObjectPropertyScope = kAudioObjectPropertyScopeGlobal,
                             _ elem: AudioObjectPropertyElement = kAudioObjectPropertyElementMain) -> AudioObjectPropertyAddress {
        AudioObjectPropertyAddress(mSelector: sel, mScope: scope, mElement: elem)
    }

    private static func get<T>(_ obj: AudioObjectID, _ a: AudioObjectPropertyAddress, _ initial: T) -> T? {
        var a = a, v = initial
        var size = UInt32(MemoryLayout<T>.size)
        let r = withUnsafeMutableBytes(of: &v) { AudioObjectGetPropertyData(obj, &a, 0, nil, &size, $0.baseAddress!) }
        return r == noErr ? v : nil
    }

    private static func array<T>(_ obj: AudioObjectID, _ a: AudioObjectPropertyAddress, _ zero: T) -> [T] {
        var a = a
        var size: UInt32 = 0
        guard AudioObjectGetPropertyDataSize(obj, &a, 0, nil, &size) == noErr, size > 0 else { return [] }
        var out = [T](repeating: zero, count: Int(size) / MemoryLayout<T>.stride)
        let r = out.withUnsafeMutableBytes { AudioObjectGetPropertyData(obj, &a, 0, nil, &size, $0.baseAddress!) }
        guard r == noErr else { return [] }
        return out
    }

    private static func name(_ id: AudioObjectID) -> String {
        var a = addr(kAudioObjectPropertyName)
        var name: Unmanaged<CFString>?
        var size = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
        let r = withUnsafeMutablePointer(to: &name) { AudioObjectGetPropertyData(id, &a, 0, nil, &size, $0) }
        guard r == noErr, let n = name?.takeRetainedValue() else { return "Unknown" }
        return n as String
    }

    static func outputDevices() -> [AudioDevice] {
        let ids = array(AudioObjectID(kAudioObjectSystemObject), addr(kAudioHardwarePropertyDevices), AudioObjectID(0))
        return ids.compactMap { id in
            var a = addr(kAudioDevicePropertyStreams, kAudioObjectPropertyScopeOutput)
            var size: UInt32 = 0
            guard AudioObjectGetPropertyDataSize(id, &a, 0, nil, &size) == noErr, size > 0 else { return nil }
            return AudioDevice(id: id, name: name(id))
        }
    }

    static var defaultOutput: AudioObjectID {
        get { get(AudioObjectID(kAudioObjectSystemObject), addr(kAudioHardwarePropertyDefaultOutputDevice), AudioObjectID(0)) ?? 0 }
        set {
            var a = addr(kAudioHardwarePropertyDefaultOutputDevice)
            var v = newValue
            AudioObjectSetPropertyData(AudioObjectID(kAudioObjectSystemObject), &a, 0, nil,
                                       UInt32(MemoryLayout<AudioObjectID>.size), &v)
        }
    }

    private static func volumeAddresses(_ dev: AudioObjectID) -> [AudioObjectPropertyAddress] {
        let candidates = [
            addr(kAudioHardwareServiceDeviceProperty_VirtualMainVolume, kAudioObjectPropertyScopeOutput),
            addr(kAudioDevicePropertyVolumeScalar, kAudioObjectPropertyScopeOutput, kAudioObjectPropertyElementMain),
        ]
        for var c in candidates where AudioObjectHasProperty(dev, &c) { return [c] }
        let channels = [1, 2].map { addr(kAudioDevicePropertyVolumeScalar, kAudioObjectPropertyScopeOutput, AudioObjectPropertyElement($0)) }
        return channels.filter { var c = $0; return AudioObjectHasProperty(dev, &c) }
    }

    static func volume(_ dev: AudioObjectID) -> (value: Double, settable: Bool)? {
        let addrs = volumeAddresses(dev)
        guard var first = addrs.first, let v = get(dev, first, Float32(0)) else { return nil }
        var settable: DarwinBoolean = false
        AudioObjectIsPropertySettable(dev, &first, &settable)
        return (Double(v), settable.boolValue)
    }

    static func setVolume(_ dev: AudioObjectID, _ value: Double) {
        for var a in volumeAddresses(dev) {
            var v = Float32(max(0, min(1, value)))
            AudioObjectSetPropertyData(dev, &a, 0, nil, UInt32(MemoryLayout<Float32>.size), &v)
        }
        if value > 0, var m = Optional(addr(kAudioDevicePropertyMute, kAudioObjectPropertyScopeOutput)),
           AudioObjectHasProperty(dev, &m) {
            var zero: UInt32 = 0
            AudioObjectSetPropertyData(dev, &m, 0, nil, UInt32(MemoryLayout<UInt32>.size), &zero)
        }
    }

    static func isMuted(_ dev: AudioObjectID) -> Bool {
        (get(dev, addr(kAudioDevicePropertyMute, kAudioObjectPropertyScopeOutput), UInt32(0)) ?? 0) != 0
    }

    /// Apps currently playing sound (macOS 14.2+; returns empty on older systems).
    static func playingApps() -> [NSRunningApplication] {
        let procs = array(AudioObjectID(kAudioObjectSystemObject), addr(0x7072_7323 /* 'prs#' */), AudioObjectID(0))
        var seen = Set<pid_t>()
        var apps: [NSRunningApplication] = []
        for p in procs {
            guard (get(p, addr(0x7069_726F /* 'piro' */), UInt32(0)) ?? 0) != 0,
                  let pid = get(p, addr(0x7070_6964 /* 'ppid' */), pid_t(0)), pid > 0,
                  pid != ProcessInfo.processInfo.processIdentifier, !seen.contains(pid) else { continue }
            seen.insert(pid)
            if let app = owningApp(pid), !apps.contains(where: { $0.processIdentifier == app.processIdentifier }) {
                apps.append(app)
            }
        }
        return apps
    }

    /// Maps helper processes (e.g. "Google Chrome Helper") to the app that contains them.
    private static func owningApp(_ pid: pid_t) -> NSRunningApplication? {
        if let app = NSRunningApplication(processIdentifier: pid), app.activationPolicy == .regular { return app }
        var buf = [CChar](repeating: 0, count: 4096)
        guard proc_pidpath(pid, &buf, UInt32(buf.count)) > 0 else { return nil }
        let path = String(cString: buf)
        guard let r = path.range(of: ".app/") else { return NSRunningApplication(processIdentifier: pid) }
        let bundle = String(path[..<r.lowerBound]) + ".app"
        return NSWorkspace.shared.runningApplications.first { $0.bundleURL?.path == bundle }
            ?? NSRunningApplication(processIdentifier: pid)
    }
}
