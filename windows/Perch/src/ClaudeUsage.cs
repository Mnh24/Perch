// ClaudeUsage — totals Claude Code token usage from its local session logs (%USERPROFILE%\.claude\projects\**\*.jsonl).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Perch
{
    public class ClaudeDay
    {
        public double Input, Output, CacheRead, CacheWrite;
        public double Total => Input + Output + CacheRead + CacheWrite;
        public void Add(ClaudeDay o) { Input += o.Input; Output += o.Output; CacheRead += o.CacheRead; CacheWrite += o.CacheWrite; }
    }

    public class ClaudeSummary
    {
        public ClaudeDay Today = new ClaudeDay();
        public double[] Days = new double[7];   // oldest → today
        public double WeekTotal => Days.Sum();
        public List<(string name, double share)> Models = new List<(string, double)>();
        public bool Available;
    }

    public static class ClaudeUsage
    {
        class Record { public string Key; public DateTime Day; public string Model; public ClaudeDay Usage; }
        class FileState { public long Offset; public List<Record> Records = new List<Record>(); }

        static readonly Dictionary<string, FileState> files = new Dictionary<string, FileState>();
        static bool running;
        public static ClaudeSummary Summary = new ClaudeSummary();
        public static event Action Changed;

        public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");

        public static void Refresh()
        {
            if (running) return;
            running = true;
            Task.Run(() =>
            {
                ClaudeSummary s;
                try { s = Scan(); } catch { s = new ClaudeSummary(); }
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    running = false;
                    Summary = s;
                    Changed?.Invoke();
                }));
            });
        }

        static ClaudeSummary Scan()
        {
            var todayStart = DateTime.Today;
            var weekStart = todayStart.AddDays(-6);
            if (!Directory.Exists(Root)) return new ClaudeSummary();
            var seenPaths = new HashSet<string>();
            foreach (var path in Directory.EnumerateFiles(Root, "*.jsonl", SearchOption.AllDirectories))
            {
                FileInfo fi;
                try { fi = new FileInfo(path); } catch { continue; }
                if (fi.LastWriteTime < weekStart) continue;
                seenPaths.Add(path);
                if (!files.TryGetValue(path, out var st)) { st = new FileState(); files[path] = st; }
                if (fi.Length < st.Offset) { st = new FileState(); files[path] = st; }   // file rewritten
                if (fi.Length > st.Offset) Parse(path, st, weekStart);
            }
            foreach (var k in files.Keys.Where(k => !seenPaths.Contains(k)).ToList()) files.Remove(k);

            var summary = new ClaudeSummary { Available = true };
            var seen = new HashSet<string>();
            var modelTotals = new Dictionary<string, double>();
            foreach (var st in files.Values)
            {
                foreach (var r in st.Records)
                {
                    if (r.Day < weekStart || !seen.Add(r.Key)) continue;
                    int idx = (int)(r.Day - weekStart).TotalDays;
                    if (idx < 0 || idx > 6) continue;
                    summary.Days[idx] += r.Usage.Total;
                    if (idx == 6)
                    {
                        summary.Today.Add(r.Usage);
                        modelTotals[r.Model] = (modelTotals.TryGetValue(r.Model, out double v) ? v : 0) + r.Usage.Total;
                    }
                }
            }
            double t = modelTotals.Values.Sum();
            summary.Models = modelTotals.OrderByDescending(kv => kv.Value)
                .Select(kv => (PrettyModel(kv.Key), t > 0 ? kv.Value / t : 0)).ToList();
            return summary;
        }

        static void Parse(string path, FileState st, DateTime weekStart)
        {
            byte[] data;
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                fs.Seek(st.Offset, SeekOrigin.Begin);
                using var ms = new MemoryStream();
                fs.CopyTo(ms);
                data = ms.ToArray();
            }
            catch { return; }
            if (data.Length == 0) return;
            // Only consume complete lines; a partly written last line is read next time.
            int lastNL = Array.LastIndexOf(data, (byte)'\n');
            if (lastNL < 0) return;
            st.Offset += lastNL + 1;
            string text = Encoding.UTF8.GetString(data, 0, lastNL + 1);
            foreach (var line in text.Split('\n'))
            {
                if (line.Length == 0 || !line.Contains("\"output_tokens\"")) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (!root.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object) continue;
                    if (!msg.TryGetProperty("usage", out var u) || u.ValueKind != JsonValueKind.Object) continue;
                    if (!root.TryGetProperty("timestamp", out var tsEl)) continue;
                    if (!DateTime.TryParse(tsEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc)) continue;
                    var local = utc.ToLocalTime();
                    if (local < weekStart) continue;
                    string model = msg.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : "unknown";
                    if (model == "<synthetic>") continue;
                    double N(string k) => u.TryGetProperty(k, out var e) && e.ValueKind == JsonValueKind.Number ? e.GetDouble() : 0;
                    var usage = new ClaudeDay
                    {
                        Input = N("input_tokens"), Output = N("output_tokens"),
                        CacheRead = N("cache_read_input_tokens"), CacheWrite = N("cache_creation_input_tokens"),
                    };
                    string id = msg.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : Guid.NewGuid().ToString();
                    string req = root.TryGetProperty("requestId", out var rq) && rq.ValueKind == JsonValueKind.String ? rq.GetString() : "";
                    st.Records.Add(new Record { Key = id + "|" + req, Day = local.Date, Model = model, Usage = usage });
                }
                catch { }
            }
            st.Records.RemoveAll(r => r.Day < weekStart);
        }

        /// "claude-opus-5-5" → "Opus 5.5", "claude-sonnet-4-5-20250929" → "Sonnet 4.5"
        public static string PrettyModel(string id)
        {
            var parts = id.Replace("claude-", "").Split('-').Where(p => !(p.Length >= 8 && p.All(char.IsDigit))).ToList();
            var family = parts.FirstOrDefault(p => p.Length > 0 && char.IsLetter(p[0]));
            if (family == null) return id;
            var version = string.Join(".", parts.Where(p => p.Length > 0 && p.All(char.IsDigit)));
            return char.ToUpper(family[0]) + family.Substring(1) + (version.Length == 0 ? "" : " " + version);
        }
    }
}
