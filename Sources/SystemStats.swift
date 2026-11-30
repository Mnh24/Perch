// SystemStats — CPU, memory, network, disk, GPU and process sampling.

import Foundation
import Darwin
import IOKit
import SystemConfiguration
import AppKit

// MARK: - Helpers

func sysctlString(_ name: String) -> String {
    var size = 0
    sysctlbyname(name, nil, &size, nil, 0)
    guard size > 0 else { return "" }
    var buf = [CChar](repeating: 0, count: size)
    sysctlbyname(name, &buf, &size, nil, 0)
    return String(cString: buf)
}

func sysctlValue<T>(_ name: String, _ initial: T) -> T {
    var v = initial
    var size = MemoryLayout<T>.size
    _ = withUnsafeMutableBytes(of: &v) { sysctlbyname(name, $0.baseAddress, &size, nil, 0) }
    return v
}

func bootTime() -> Date {
    let tv = sysctlValue("kern.boottime", timeval())
    return Date(timeIntervalSince1970: TimeInterval(tv.tv_sec))
}

func fmtBytes(_ b: Double, base: Double = 1000, digits: Int = 1) -> String {
    let units = ["B", "KB", "MB", "GB", "TB"]
    var v = max(b, 0), i = 0
    while v >= base && i < units.count - 1 { v /= base; i += 1 }
    if i == 0 { return "\(Int(v)) B" }
    return String(format: "%.\(digits)f %@", v, units[i])
}

func fmtRate(_ b: Double) -> String { fmtBytes(b) + "/s" }

func fmtTokens(_ n: Double) -> String {
    switch n {
    case 1_000_000_000...: return String(format: "%.1fB", n / 1_000_000_000)
    case 1_000_000...: return String(format: n >= 100_000_000 ? "%.0fM" : "%.1fM", n / 1_000_000)
    case 1_000...: return String(format: "%.0fK", n / 1_000)
    default: return "\(Int(n))"
    }
}

func fmtUptime(_ t: TimeInterval) -> String {
    let m = Int(t / 60), h = m / 60, d = h / 24
    if d > 0 { return "\(d)d \(h % 24)h" }
    if h > 0 { return "\(h)h \(m % 60)m" }
    return "\(m)m"
}

struct History {
    private(set) var values: [Double] = []
    static let cap = 60
    mutating func add(_ v: Double) {
        values.append(v)
        if values.count > History.cap { values.removeFirst(values.count - History.cap) }
    }
}

// MARK: - CPU

final class CPUReader {
    private var prev: [[UInt32]] = []

    func read() -> (user: Double, sys: Double, cores: [Double]) {
        var count: natural_t = 0
        var info: processor_info_array_t?
        var n: mach_msg_type_number_t = 0
        guard host_processor_info(mach_host_self(), PROCESSOR_CPU_LOAD_INFO, &count, &info, &n) == KERN_SUCCESS,
              let info else { return (0, 0, []) }
        let states = Int(CPU_STATE_MAX)
        var cur: [[UInt32]] = []
        for i in 0..<Int(count) {
            cur.append((0..<states).map { UInt32(bitPattern: info[i * states + $0]) })
        }
        vm_deallocate(mach_task_self_, vm_address_t(UInt(bitPattern: info)),
                      vm_size_t(Int(n) * MemoryLayout<integer_t>.stride))
        defer { prev = cur }
        guard prev.count == cur.count else { return (0, 0, cur.map { _ in 0 }) }

        var tu = 0.0, ts = 0.0, tt = 0.0
        var cores: [Double] = []
        for (c, p) in zip(cur, prev) {
            let d = (0..<states).map { Double(c[$0] &- p[$0]) }
            let user = d[Int(CPU_STATE_USER)] + d[Int(CPU_STATE_NICE)]
            let sys = d[Int(CPU_STATE_SYSTEM)]
            let total = d.reduce(0, +)
            tu += user; ts += sys; tt += total
            cores.append(total > 0 ? (user + sys) / total : 0)
        }
        return tt > 0 ? (tu / tt, ts / tt, cores) : (0, 0, cores)
    }
}

func loadAverage() -> [Double] {
    var l = [Double](repeating: 0, count: 3)
    getloadavg(&l, 3)
    return l
}

// MARK: - Memory

struct MemInfo {
    var total = 0.0, used = 0.0, app = 0.0, wired = 0.0, compressed = 0.0, swap = 0.0
    var pressure = 1   // 1 normal, 2 warning, 4 critical
    var pressureText: String { pressure >= 4 ? "Critical" : pressure >= 2 ? "Warning" : "Normal" }
}

func readMemory() -> MemInfo {
    var m = MemInfo()
    m.total = Double(ProcessInfo.processInfo.physicalMemory)
    var s = vm_statistics64()
    var count = mach_msg_type_number_t(MemoryLayout<vm_statistics64>.stride / MemoryLayout<integer_t>.stride)
    let r = withUnsafeMutablePointer(to: &s) {
        $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
            host_statistics64(mach_host_self(), HOST_VM_INFO64, $0, &count)
        }
    }
    guard r == KERN_SUCCESS else { return m }
    let page = Double(vm_kernel_page_size)
    m.app = Double(s.internal_page_count &- s.purgeable_count) * page
    m.wired = Double(s.wire_count) * page
    m.compressed = Double(s.compressor_page_count) * page
    m.used = m.app + m.wired + m.compressed
    m.swap = Double(sysctlValue("vm.swapusage", xsw_usage()).xsu_used)
    m.pressure = Int(sysctlValue("kern.memorystatus_vm_pressure_level", Int32(1)))
    return m
}

// MARK: - Network

final class NetReader {
    private var prev: (i: UInt64, o: UInt64, t: Date, name: String)?
    private let store = SCDynamicStoreCreate(nil, "Perch" as CFString, nil, nil)
    private(set) var iface = ""
    private(set) var ip = ""

    private func primaryInterface() -> String {
        guard let store,
              let d = SCDynamicStoreCopyValue(store, "State:/Network/Global/IPv4" as CFString) as? [String: Any]
        else { return "" }
        return d["PrimaryInterface"] as? String ?? ""
    }

    private func counters(_ name: String) -> (UInt64, UInt64)? {
        var mib: [Int32] = [CTL_NET, PF_ROUTE, 0, 0, NET_RT_IFLIST2, 0]
        var len = 0
        guard sysctl(&mib, 6, nil, &len, nil, 0) == 0, len > 0 else { return nil }
        var buf = [UInt8](repeating: 0, count: len)
        guard sysctl(&mib, 6, &buf, &len, nil, 0) == 0 else { return nil }
        let wantIndex = if_nametoindex(name)
        return buf.withUnsafeBytes { raw -> (UInt64, UInt64)? in
            var off = 0
            while off + MemoryLayout<if_msghdr>.size <= len {
                let hdr = raw.loadUnaligned(fromByteOffset: off, as: if_msghdr.self)
                if hdr.ifm_msglen == 0 { break }
                if hdr.ifm_type == 0x12 /* RTM_IFINFO2 */ {
                    let h2 = raw.loadUnaligned(fromByteOffset: off, as: if_msghdr2.self)
                    if UInt32(h2.ifm_index) == wantIndex {
                        return (h2.ifm_data.ifi_ibytes, h2.ifm_data.ifi_obytes)
                    }
                }
                off += Int(hdr.ifm_msglen)
            }
            return nil
        }
    }

    private func ipv4(_ name: String) -> String {
        var addrs: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&addrs) == 0 else { return "" }
        defer { freeifaddrs(addrs) }
        var p = addrs
        while let a = p {
            if let sa = a.pointee.ifa_addr, sa.pointee.sa_family == UInt8(AF_INET),
               String(cString: a.pointee.ifa_name) == name {
                var host = [CChar](repeating: 0, count: Int(NI_MAXHOST))
                getnameinfo(sa, socklen_t(sa.pointee.sa_len), &host, socklen_t(host.count), nil, 0, NI_NUMERICHOST)
                return String(cString: host)
            }
            p = a.pointee.ifa_next
        }
        return ""
    }

    func read() -> (down: Double, up: Double) {
        let name = primaryInterface()
        if name != iface { iface = name; ip = name.isEmpty ? "" : ipv4(name) }
        guard !name.isEmpty, let (i, o) = counters(name) else { prev = nil; return (0, 0) }
        let now = Date()
        defer { prev = (i, o, now, name) }
        guard let p = prev, p.name == name, i >= p.i, o >= p.o else { return (0, 0) }
        let dt = max(now.timeIntervalSince(p.t), 0.001)
        return (Double(i - p.i) / dt, Double(o - p.o) / dt)
    }

    func refreshIP() { if !iface.isEmpty { ip = ipv4(iface) } }
}

// MARK: - Disk

func diskSpace() -> (free: Double, total: Double) {
    let keys: Set<URLResourceKey> = [.volumeAvailableCapacityForImportantUsageKey, .volumeTotalCapacityKey]
    guard let v = try? URL(fileURLWithPath: "/").resourceValues(forKeys: keys) else { return (0, 0) }
    return (Double(v.volumeAvailableCapacityForImportantUsage ?? 0), Double(v.volumeTotalCapacity ?? 0))
}

final class DiskIOReader {
    private var prev: (r: UInt64, w: UInt64, t: Date)?

    private func totals() -> (UInt64, UInt64) {
        var it: io_iterator_t = 0
        guard IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("IOBlockStorageDriver"), &it) == KERN_SUCCESS
        else { return (0, 0) }
        defer { IOObjectRelease(it) }
        var r: UInt64 = 0, w: UInt64 = 0
        while case let s = IOIteratorNext(it), s != 0 {
            if let st = IORegistryEntryCreateCFProperty(s, "Statistics" as CFString, kCFAllocatorDefault, 0)?
                .takeRetainedValue() as? [String: Any] {
                r += (st["Bytes (Read)"] as? NSNumber)?.uint64Value ?? 0
                w += (st["Bytes (Write)"] as? NSNumber)?.uint64Value ?? 0
            }
            IOObjectRelease(s)
        }
        return (r, w)
    }

    func read() -> (read: Double, write: Double) {
        let (r, w) = totals()
        let now = Date()
        defer { prev = (r, w, now) }
        guard let p = prev, r >= p.r, w >= p.w else { return (0, 0) }
        let dt = max(now.timeIntervalSince(p.t), 0.001)
        return (Double(r - p.r) / dt, Double(w - p.w) / dt)
    }
}

// MARK: - GPU

func gpuUtilization() -> Double {
    var it: io_iterator_t = 0
    guard IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("IOAccelerator"), &it) == KERN_SUCCESS
    else { return 0 }
    defer { IOObjectRelease(it) }
    var best = 0.0
    while case let s = IOIteratorNext(it), s != 0 {
        if let st = IORegistryEntryCreateCFProperty(s, "PerformanceStatistics" as CFString, kCFAllocatorDefault, 0)?
            .takeRetainedValue() as? [String: Any],
           let u = st["Device Utilization %"] as? NSNumber {
            best = max(best, u.doubleValue / 100)
        }
        IOObjectRelease(s)
    }
    return best
}

// MARK: - Processes

struct ProcRow: Identifiable {
    let id: pid_t
    let name: String
    let cpu: Double     // percent of one core
    let mem: Double     // bytes
    let icon: NSImage?
    let app: NSRunningApplication?
}

final class ProcReader {
    private var prev: [pid_t: UInt64] = [:]
    private var prevTime: UInt64 = 0
    private var nameCache: [pid_t: (String, NSImage?, NSRunningApplication?)] = [:]
    private let nsPerTick: Double
    private(set) var all: [(pid: pid_t, cpu: Double, mem: Double)] = []

    init() {
        var tb = mach_timebase_info()
        mach_timebase_info(&tb)
        nsPerTick = Double(tb.numer) / Double(tb.denom)
    }

    func sample() {
        let n = proc_listallpids(nil, 0)
        guard n > 0 else { return }
        var pids = [pid_t](repeating: 0, count: Int(n) + 64)
        let got = proc_listallpids(&pids, Int32(pids.count * MemoryLayout<pid_t>.size))
        let now = mach_absolute_time()
        let elapsed = prevTime > 0 ? Double(now - prevTime) * nsPerTick : 0
        var cur: [pid_t: UInt64] = [:]
        var rows: [(pid_t, Double, Double)] = []
        let size = Int32(MemoryLayout<proc_taskinfo>.size)
        for pid in pids.prefix(Int(max(got, 0))) where pid > 0 {
            var ti = proc_taskinfo()
            guard proc_pidinfo(pid, PROC_PIDTASKINFO, 0, &ti, size) == size else { continue }
            let t = ti.pti_total_user + ti.pti_total_system
            cur[pid] = t
            var cpu = 0.0
            if elapsed > 0, let p = prev[pid], t >= p { cpu = Double(t - p) * nsPerTick / elapsed * 100 }
            rows.append((pid, cpu, Double(ti.pti_resident_size)))
        }
        prev = cur
        prevTime = now
        all = rows.map { (pid: $0.0, cpu: $0.1, mem: $0.2) }
        nameCache = nameCache.filter { cur[$0.key] != nil }
    }

    func top(byMemory: Bool, count: Int) -> [ProcRow] {
        let sorted = all.sorted { byMemory ? $0.mem > $1.mem : $0.cpu > $1.cpu }
        return sorted.prefix(count).map { r in
            let (name, icon, app) = info(r.pid)
            return ProcRow(id: r.pid, name: name, cpu: r.cpu, mem: r.mem, icon: icon, app: app)
        }
    }

    private func info(_ pid: pid_t) -> (String, NSImage?, NSRunningApplication?) {
        if let c = nameCache[pid] { return c }
        var result: (String, NSImage?, NSRunningApplication?)
        if let app = NSRunningApplication(processIdentifier: pid), let name = app.localizedName {
            result = (name, app.icon, app)
        } else {
            var buf = [CChar](repeating: 0, count: 4096)
            proc_pidpath(pid, &buf, UInt32(buf.count))
            let path = String(cString: buf)
            var name = (path as NSString).lastPathComponent
            if name.isEmpty {
                var nb = [CChar](repeating: 0, count: 256)
                proc_name(pid, &nb, UInt32(nb.count))
                name = String(cString: nb)
            }
            // Helper processes inside an .app bundle get that app's icon
            var icon: NSImage?
            if let r = path.range(of: ".app/") {
                icon = NSWorkspace.shared.icon(forFile: String(path[..<r.lowerBound]) + ".app")
            }
            result = (name.isEmpty ? "pid \(pid)" : name, icon, nil)
        }
        nameCache[pid] = result
        return result
    }
}
