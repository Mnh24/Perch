// ClaudeUsage — totals Claude Code token usage from its local session logs (~/.claude/projects/**/*.jsonl).

import Foundation

struct ClaudeDay {
    var input = 0.0, output = 0.0, cacheRead = 0.0, cacheWrite = 0.0
    var total: Double { input + output + cacheRead + cacheWrite }
    mutating func add(_ o: ClaudeDay) {
        input += o.input; output += o.output; cacheRead += o.cacheRead; cacheWrite += o.cacheWrite
    }
}

struct ClaudeSummary {
    var today = ClaudeDay()
    var days: [Double] = Array(repeating: 0, count: 7)   // oldest → today
    var weekTotal: Double { days.reduce(0, +) }
    var models: [(name: String, share: Double)] = []
    var available = false
}

private struct UsageRecord {
    let key: String
    let day: Date
    let model: String
    let usage: ClaudeDay
}

final class ClaudeUsageReader {
    private struct FileState { var size: UInt64; var offset: UInt64; var records: [UsageRecord] }
    private var files: [String: FileState] = [:]
    private let queue = DispatchQueue(label: "claude-usage", qos: .utility)
    private var running = false
    private let iso: ISO8601DateFormatter = {
        let f = ISO8601DateFormatter()
        f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return f
    }()

    static let root = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".claude/projects")

    func refresh(_ done: @escaping (ClaudeSummary) -> Void) {
        guard !running else { return }
        running = true
        queue.async { [self] in
            let s = scan()
            DispatchQueue.main.async { self.running = false; done(s) }
        }
    }

    private func scan() -> ClaudeSummary {
        let cal = Calendar.current
        let todayStart = cal.startOfDay(for: Date())
        guard let weekStart = cal.date(byAdding: .day, value: -6, to: todayStart) else { return ClaudeSummary() }
        let fm = FileManager.default
        guard fm.fileExists(atPath: ClaudeUsageReader.root.path) else { return ClaudeSummary() }

        var seenPaths = Set<String>()
        if let en = fm.enumerator(at: ClaudeUsageReader.root,
                                  includingPropertiesForKeys: [.contentModificationDateKey, .fileSizeKey],
                                  options: [.skipsHiddenFiles]) {
            for case let url as URL in en where url.pathExtension == "jsonl" {
                guard let v = try? url.resourceValues(forKeys: [.contentModificationDateKey, .fileSizeKey]),
                      let mod = v.contentModificationDate, mod >= weekStart else { continue }
                let path = url.path
                seenPaths.insert(path)
                let size = UInt64(v.fileSize ?? 0)
                var st = files[path] ?? FileState(size: 0, offset: 0, records: [])
                if size < st.offset { st = FileState(size: 0, offset: 0, records: []) }   // file rewritten
                if size > st.offset { parse(path, &st, weekStart: weekStart) }
                st.size = size
                files[path] = st
            }
        }
        files = files.filter { seenPaths.contains($0.key) }

        var summary = ClaudeSummary()
        summary.available = true
        var seen = Set<String>()
        var modelTotals: [String: Double] = [:]
        for st in files.values {
            for r in st.records where r.day >= weekStart && seen.insert(r.key).inserted {
                let idx = cal.dateComponents([.day], from: weekStart, to: r.day).day ?? -1
                guard (0..<7).contains(idx) else { continue }
                summary.days[idx] += r.usage.total
                if idx == 6 {
                    summary.today.add(r.usage)
                    modelTotals[r.model, default: 0] += r.usage.total
                }
            }
        }
        let t = modelTotals.values.reduce(0, +)
        summary.models = modelTotals.sorted { $0.value > $1.value }
            .map { (ClaudeUsageReader.prettyModel($0.key), t > 0 ? $0.value / t : 0) }
        return summary
    }

    private func parse(_ path: String, _ st: inout FileState, weekStart: Date) {
        guard let h = FileHandle(forReadingAtPath: path) else { return }
        defer { try? h.close() }
        try? h.seek(toOffset: st.offset)
        guard let data = try? h.readToEnd(), !data.isEmpty else { return }
        // Only consume complete lines; a partly written last line is read next time.
        guard let lastNL = data.lastIndex(of: 0x0A) else { return }
        let complete = data[data.startIndex...lastNL]
        st.offset += UInt64(complete.count)
        let cal = Calendar.current
        let marker = Data("\"output_tokens\"".utf8)

        for line in complete.split(separator: 0x0A, omittingEmptySubsequences: true) {
            guard line.range(of: marker) != nil,
                  let obj = try? JSONSerialization.jsonObject(with: line) as? [String: Any],
                  let msg = obj["message"] as? [String: Any],
                  let u = msg["usage"] as? [String: Any],
                  let ts = obj["timestamp"] as? String, let date = iso.date(from: ts),
                  date >= weekStart else { continue }
            let model = msg["model"] as? String ?? "unknown"
            if model == "<synthetic>" { continue }
            func n(_ k: String) -> Double { (u[k] as? NSNumber)?.doubleValue ?? 0 }
            let usage = ClaudeDay(input: n("input_tokens"), output: n("output_tokens"),
                                  cacheRead: n("cache_read_input_tokens"), cacheWrite: n("cache_creation_input_tokens"))
            let key = "\(msg["id"] as? String ?? UUID().uuidString)|\(obj["requestId"] as? String ?? "")"
            st.records.append(UsageRecord(key: key, day: cal.startOfDay(for: date), model: model, usage: usage))
        }
        st.records.removeAll { $0.day < weekStart }
    }

    /// "claude-opus-5-5" → "Opus 5.5", "claude-sonnet-4-5-20250929" → "Sonnet 4.5"
    static func prettyModel(_ id: String) -> String {
        var parts = id.replacingOccurrences(of: "claude-", with: "").split(separator: "-").map(String.init)
        parts.removeAll { $0.count >= 8 && $0.allSatisfy(\.isNumber) }
        guard let family = parts.first(where: { $0.first?.isLetter == true }) else { return id }
        let version = parts.filter { $0.allSatisfy(\.isNumber) }.joined(separator: ".")
        return family.prefix(1).uppercased() + family.dropFirst() + (version.isEmpty ? "" : " \(version)")
    }
}
