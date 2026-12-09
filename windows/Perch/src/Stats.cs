// Stats — live system numbers for the dashboard: CPU, memory, network, disk, GPU, temperatures and
// top processes. Sampled every two seconds on a background thread.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Perch
{
    /// A small wrapper over Windows performance counters (PDH).
    public sealed class Pdh : IDisposable
    {
        [StructLayout(LayoutKind.Explicit, Size = 16)]
        struct PDH_FMT_COUNTERVALUE
        {
            [FieldOffset(0)] public uint CStatus;
            [FieldOffset(8)] public double doubleValue;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQuery(string src, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint fmt, out uint type, out PDH_FMT_COUNTERVALUE value);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint fmt, ref uint size, out uint count, IntPtr buffer);
        [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);

        const uint PDH_FMT_DOUBLE = 0x200, PDH_FMT_NOCAP100 = 0x8000, PDH_MORE_DATA = 0x800007D2;
        IntPtr query;

        public Pdh() { PdhOpenQuery(null, IntPtr.Zero, out query); }

        public IntPtr Add(string path)
        {
            if (query == IntPtr.Zero) return IntPtr.Zero;
            return PdhAddEnglishCounter(query, path, IntPtr.Zero, out IntPtr c) == 0 ? c : IntPtr.Zero;
        }

        public void Collect() { if (query != IntPtr.Zero) PdhCollectQueryData(query); }

        public double? Get(IntPtr counter)
        {
            if (counter == IntPtr.Zero) return null;
            if (PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out _, out var v) != 0) return null;
            return v.CStatus <= 1 ? v.doubleValue : (double?)null;
        }

        public List<(string name, double value)> GetArray(IntPtr counter)
        {
            var list = new List<(string, double)>();
            if (counter == IntPtr.Zero) return list;
            uint size = 0;
            uint r = PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out uint count, IntPtr.Zero);
            if (r != PDH_MORE_DATA || size == 0) return list;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out count, buf) != 0) return list;
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = buf + i * 24;
                    string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                    uint status = (uint)Marshal.ReadInt32(item + 8);
                    double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item + 16));
                    if (status <= 1) list.Add((name, value));
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            return list;
        }

        public void Dispose() { if (query != IntPtr.Zero) PdhCloseQuery(query); query = IntPtr.Zero; }
    }

    public class ProcInfo
    {
        public string Name;
        public string Key;
        public double Cpu;     // percent of the whole CPU
        public double Mem;     // bytes
        public int Count;
        public List<int> Pids = new List<int>();
        public string Path;
    }

    public static class Stats
    {
        public static event Action Changed;
        public static bool Visible;   // the dashboard is open: sample processes too

        public static string HostName = Environment.MachineName;
        public static string CpuName = "";
        public static string Uptime = "";

        public static double CpuUser, CpuSys;
        public static double[] Cores = new double[0];
        public static int Processes, Threads, Handles;

        public static double MemTotal, MemUsed, MemLoad, CommitUsed, CommitLimit, Cached, PageFileUse;

        public static double NetDown, NetUp;
        public static string Iface = "", Ip = "";

        public static double DiskFree, DiskTotal, DiskRead, DiskWrite;
        public static string DiskName = "C:";

        public static double Gpu;
        public static double? CpuTemp, GpuTemp;
        public static List<double> Fans = new List<double>();
        public static string GpuName = "";

        public static List<ProcInfo> Procs = new List<ProcInfo>();

        public static readonly History CpuHist = new History(), MemHist = new History(), DownHist = new History(),
            UpHist = new History(), ReadHist = new History(), WriteHist = new History(), GpuHist = new History();

        static Pdh pdh;
        static IntPtr cUser, cPriv, cCores, cRead, cWrite, cGpu, cTemp, cPage;
        static Timer timer;
        static long lastRx, lastTx;
        static DateTime lastNet = DateTime.MinValue;
        static readonly Dictionary<int, (TimeSpan cpu, DateTime at)> lastCpu = new Dictionary<int, (TimeSpan, DateTime)>();
        static int tick;
        static readonly object gate = new object();

        public static void Start()
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                CpuName = (k?.GetValue("ProcessorNameString") as string ?? "").Trim();
                CpuName = CpuName.Replace("(R)", "").Replace("(TM)", "").Replace("  ", " ");
                int at = CpuName.IndexOf(" CPU @", StringComparison.Ordinal);
                if (at > 0) CpuName = CpuName.Substring(0, at);
            }
            catch { }
            pdh = new Pdh();
            cUser = pdh.Add(@"\Processor(_Total)\% User Time");
            cPriv = pdh.Add(@"\Processor(_Total)\% Privileged Time");
            cCores = pdh.Add(@"\Processor(*)\% Processor Time");
            cRead = pdh.Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
            cWrite = pdh.Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
            cGpu = pdh.Add(@"\GPU Engine(*engtype_3D)\Utilization Percentage");
            cTemp = pdh.Add(@"\Thermal Zone Information(*)\Temperature");
            cPage = pdh.Add(@"\Paging File(_Total)\% Usage");
            pdh.Collect();
            timer = new Timer(_ => Sample(), null, 500, 2000);
        }

        public static void SampleNow() => ThreadPool.QueueUserWorkItem(_ => Sample());

        static void Sample()
        {
            if (!Monitor.TryEnter(gate)) return;
            try
            {
                tick++;
                pdh.Collect();
                double user = (pdh.Get(cUser) ?? 0) / 100, sys = (pdh.Get(cPriv) ?? 0) / 100;
                var cores = pdh.GetArray(cCores).Where(c => c.name != "_Total")
                    .OrderBy(c => int.TryParse(c.name, out int n) ? n : 999).Select(c => Math.Min(1, c.value / 100)).ToArray();
                double read = pdh.Get(cRead) ?? 0, write = pdh.Get(cWrite) ?? 0;
                double gpu = Math.Min(1, pdh.GetArray(cGpu).GroupBy(g => LuidOf(g.name)).Select(g => g.Sum(x => x.value)).DefaultIfEmpty(0).Max() / 100);
                var temps = pdh.GetArray(cTemp).Select(t => t.value).Where(t => t > 280 && t < 400).ToList();
                double? cpuTemp = temps.Count > 0 ? temps.Max() - 273.15 : (double?)null;
                double page = pdh.Get(cPage) ?? 0;

                var ms = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
                Native.GlobalMemoryStatusEx(ref ms);
                Native.GetPerformanceInfo(out var pi, Marshal.SizeOf<Native.PERFORMANCE_INFORMATION>());
                double pageSize = (double)(ulong)pi.PageSize;

                // Network
                long rx = 0, tx = 0;
                string iface = "", ip = "";
                try
                {
                    foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback
                            || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                        var st = n.GetIPStatistics();
                        rx += st.BytesReceived;
                        tx += st.BytesSent;
                        var props = n.GetIPProperties();
                        if (iface == "" && props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.ToString().StartsWith("0.")))
                        {
                            iface = n.Name;
                            ip = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "";
                        }
                    }
                }
                catch { }
                var now = DateTime.UtcNow;
                double down = 0, up = 0;
                if (lastNet != DateTime.MinValue)
                {
                    double secs = Math.Max(0.1, (now - lastNet).TotalSeconds);
                    down = Math.Max(0, (rx - lastRx) / secs);
                    up = Math.Max(0, (tx - lastTx) / secs);
                }
                lastRx = rx; lastTx = tx; lastNet = now;

                // Disk
                double free = 0, total = 0;
                string diskName = "C:";
                try
                {
                    var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
                    free = d.AvailableFreeSpace; total = d.TotalSize; diskName = d.Name.TrimEnd('\\');
                }
                catch { }

                List<ProcInfo> procs = Visible || tick % 5 == 1 ? ReadProcesses() : null;
                if (tick % 5 == 1) ReadNvidia();

                var up_ = TimeSpan.FromMilliseconds(Environment.TickCount64);
                string uptime = up_.TotalDays >= 1 ? $"{(int)up_.TotalDays}d {up_.Hours}h" : up_.TotalHours >= 1 ? $"{(int)up_.TotalHours}h {up_.Minutes}m" : $"{up_.Minutes}m";

                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    CpuUser = user; CpuSys = sys; Cores = cores;
                    Processes = (int)pi.ProcessCount; Threads = (int)pi.ThreadCount; Handles = (int)pi.HandleCount;
                    MemTotal = ms.ullTotalPhys; MemUsed = ms.ullTotalPhys - ms.ullAvailPhys; MemLoad = ms.dwMemoryLoad;
                    CommitUsed = (double)(ulong)pi.CommitTotal * pageSize; CommitLimit = (double)(ulong)pi.CommitLimit * pageSize;
                    Cached = (double)(ulong)pi.SystemCache * pageSize; PageFileUse = page / 100;
                    NetDown = down; NetUp = up; Iface = iface; Ip = ip;
                    DiskFree = free; DiskTotal = total; DiskRead = read; DiskWrite = write; DiskName = diskName;
                    Gpu = gpu; CpuTemp = cpuTemp;
                    Uptime = uptime;
                    if (procs != null) Procs = procs;
                    CpuHist.Add(user + sys); MemHist.Add(MemTotal > 0 ? MemUsed / MemTotal : 0);
                    DownHist.Add(down); UpHist.Add(up); ReadHist.Add(read); WriteHist.Add(write); GpuHist.Add(gpu);
                    Changed?.Invoke();
                }));
            }
            catch (Exception e) { Debug.WriteLine(e); }
            finally { Monitor.Exit(gate); }
        }

        static string LuidOf(string instance)
        {
            int i = instance.IndexOf("luid_", StringComparison.Ordinal);
            if (i < 0) return "";
            int j = instance.IndexOf("_phys", i, StringComparison.Ordinal);
            return j > i ? instance.Substring(i, j - i) : instance.Substring(i);
        }

        static string nvidiaSmi;
        static bool nvidiaChecked;

        /// NVIDIA cards report temperature and fan speed through nvidia-smi, which their driver installs.
        static void ReadNvidia()
        {
            if (!nvidiaChecked)
            {
                nvidiaChecked = true;
                foreach (var p in new[] { Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"),
                    @"C:\Program Files\NVIDIA Corporation\NVSMI\nvidia-smi.exe" })
                    if (File.Exists(p)) { nvidiaSmi = p; break; }
            }
            if (nvidiaSmi == null) return;
            string output = Shell.Capture(nvidiaSmi, "--query-gpu=temperature.gpu,fan.speed,name --format=csv,noheader,nounits", 5000);
            if (string.IsNullOrWhiteSpace(output)) return;
            var parts = output.Split('\n')[0].Split(',').Select(s => s.Trim()).ToArray();
            double? t = parts.Length > 0 && double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double tv) ? tv : (double?)null;
            var fans = new List<double>();
            if (parts.Length > 1 && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double fv)) fans.Add(fv);
            string name = parts.Length > 2 ? parts[2] : "";
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => { GpuTemp = t; Fans = fans; GpuName = name; }));
        }

        static List<ProcInfo> ReadProcesses()
        {
            var now = DateTime.UtcNow;
            int cores = Environment.ProcessorCount;
            var seen = new HashSet<int>();
            var groups = new Dictionary<string, ProcInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    int pid = p.Id;
                    if (pid == 0 || pid == 4) continue;
                    seen.Add(pid);
                    double cpu = 0;
                    try
                    {
                        var t = p.TotalProcessorTime;
                        if (lastCpu.TryGetValue(pid, out var last))
                        {
                            double secs = (now - last.at).TotalSeconds;
                            if (secs > 0) cpu = (t - last.cpu).TotalSeconds / secs / cores * 100;
                        }
                        lastCpu[pid] = (t, now);
                    }
                    catch { }
                    string name = p.ProcessName;
                    if (!groups.TryGetValue(name, out var g))
                    {
                        g = new ProcInfo { Name = name, Key = name };
                        groups[name] = g;
                    }
                    g.Cpu += Math.Max(0, cpu);
                    g.Mem += p.WorkingSet64;
                    g.Count++;
                    g.Pids.Add(pid);
                    if (g.Path == null) g.Path = Native.ProcessPath((uint)pid);
                }
                catch { }
                finally { p.Dispose(); }
            }
            foreach (var dead in lastCpu.Keys.Where(k => !seen.Contains(k)).ToList()) lastCpu.Remove(dead);
            foreach (var g in groups.Values)
            {
                if (g.Path == null) continue;
                try
                {
                    var d = FileVersionInfo.GetVersionInfo(g.Path).FileDescription;
                    if (!string.IsNullOrWhiteSpace(d) && d.Length < 40) g.Name = d.Trim();
                }
                catch { }
            }
            return groups.Values.ToList();
        }

        public static List<ProcInfo> TopProcs(bool byMemory, int n = 6) =>
            (byMemory ? Procs.OrderByDescending(p => p.Mem) : Procs.OrderByDescending(p => p.Cpu)).Take(n).ToList();

        static readonly Dictionary<string, ImageSource> icons = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static ImageSource IconFor(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (icons.TryGetValue(path, out var cached)) return cached;
            ImageSource src = null;
            try
            {
                using var ico = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (ico != null)
                {
                    src = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                    src.Freeze();
                }
            }
            catch { }
            icons[path] = src;
            return src;
        }

        /// Closes an app's windows politely, and ends its background processes.
        public static void Quit(ProcInfo p)
        {
            foreach (int pid in p.Pids)
            {
                try
                {
                    using var proc = Process.GetProcessById(pid);
                    if (proc.MainWindowHandle != IntPtr.Zero) proc.CloseMainWindow();
                    else proc.Kill();
                }
                catch { }
            }
            SampleNow();
        }
    }
}
