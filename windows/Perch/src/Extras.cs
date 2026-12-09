// Extras — timer, world clocks, notes, network details, Bluetooth batteries, OCR and clean-up tools.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Media;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Perch
{
    public class BTDevice { public string Name; public int Level; }

    public static class Extras
    {
        public static event Action Changed;
        static void Notify() => Changed?.Invoke();

        // ---------- Timer ----------

        public static bool TimerRunning;
        public static string TimerLeft = "";
        static DateTime timerEnd;
        static DispatcherTimer timer;

        public static void ToggleTimer()
        {
            if (TimerRunning) { TimerRunning = false; timer?.Stop(); Notify(); Tools.NotifyChanged(); return; }
            timerEnd = DateTime.Now.AddMinutes(Prefs.Current.TimerMinutes);
            TimerRunning = true;
            if (timer == null)
            {
                timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                timer.Tick += (s, e) => Tick();
            }
            timer.Start();
            Tick();
        }

        static void Tick()
        {
            var left = timerEnd - DateTime.Now;
            if (left <= TimeSpan.Zero)
            {
                TimerRunning = false;
                timer.Stop();
                TimerLeft = "";
                SystemSounds.Exclamation.Play();
                Tray.Notify("Timer done", $"Your {Prefs.Current.TimerMinutes}-minute timer has ended.");
                Hud.Show("⏱", "Time's up");
            }
            else
            {
                TimerLeft = left.TotalHours >= 1 ? left.ToString(@"h\:mm\:ss") : left.ToString(@"m\:ss");
            }
            Notify();
            Tools.NotifyChanged();
        }

        // ---------- World clocks ----------

        public static readonly (string name, string zone)[] Cities =
        {
            ("Erbil", "Asia/Baghdad"), ("Baghdad", "Asia/Baghdad"), ("Tehran", "Asia/Tehran"), ("Istanbul", "Europe/Istanbul"),
            ("Dubai", "Asia/Dubai"), ("Riyadh", "Asia/Riyadh"), ("Cairo", "Africa/Cairo"), ("London", "Europe/London"),
            ("Berlin", "Europe/Berlin"), ("Paris", "Europe/Paris"), ("Stockholm", "Europe/Stockholm"), ("Moscow", "Europe/Moscow"),
            ("New York", "America/New_York"), ("Chicago", "America/Chicago"), ("Los Angeles", "America/Los_Angeles"),
            ("Toronto", "America/Toronto"), ("São Paulo", "America/Sao_Paulo"), ("Delhi", "Asia/Kolkata"),
            ("Beijing", "Asia/Shanghai"), ("Singapore", "Asia/Singapore"), ("Tokyo", "Asia/Tokyo"), ("Sydney", "Australia/Sydney"),
        };

        public static string CityName(string zone) => Cities.FirstOrDefault(c => c.zone == zone).name ?? zone.Split('/').Last().Replace('_', ' ');

        public static string TimeIn(string zone)
        {
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById(zone);
                return TimeZoneInfo.ConvertTime(DateTime.Now, tz).ToString("t");
            }
            catch { return "—"; }
        }

        public static void AddClock(string zone)
        {
            if (!Prefs.Current.Clocks.Contains(zone)) { Prefs.Current.Clocks.Add(zone); Prefs.Save(); Notify(); }
        }

        public static void RemoveClock(string zone) { Prefs.Current.Clocks.Remove(zone); Prefs.Save(); Notify(); }

        // ---------- Notes ----------

        static readonly string NotesFile = Path.Combine(Prefs.Dir, "notes.txt");
        static string notes;
        static DispatcherTimer notesTimer;

        public static string Notes
        {
            get
            {
                if (notes == null) { try { notes = File.Exists(NotesFile) ? File.ReadAllText(NotesFile) : ""; } catch { notes = ""; } }
                return notes;
            }
            set
            {
                notes = value ?? "";
                if (notesTimer == null)
                {
                    notesTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
                    notesTimer.Tick += (s, e) => { notesTimer.Stop(); SaveNotes(); };
                }
                notesTimer.Stop();
                notesTimer.Start();
            }
        }

        public static void SaveNotes()
        {
            if (notes == null) return;
            try { Directory.CreateDirectory(Prefs.Dir); File.WriteAllText(NotesFile, notes); } catch { }
        }

        // ---------- Network details ----------

        public static string Router = "";
        public static List<string> Dns = new List<string>();
        public static string PublicIP;
        public static string Ping;
        public static bool Pinging;
        static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        public static void RefreshNetwork()
        {
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var props = n.GetIPProperties();
                    var gw = props.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.ToString().StartsWith("0."));
                    if (gw == null) continue;
                    Router = gw.ToString();
                    Dns = props.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork || !a.IsIPv6SiteLocal).Select(a => a.ToString()).ToList();
                    break;
                }
            }
            catch { }
            Notify();
        }

        public static void FetchPublicIP()
        {
            Task.Run(async () =>
            {
                string ip;
                try { ip = (await http.GetStringAsync("https://api.ipify.org")).Trim(); } catch { ip = "Unavailable"; }
                Application.Current?.Dispatcher.BeginInvoke(new Action(() => { PublicIP = ip; Notify(); }));
            });
        }

        public static void RunPing()
        {
            if (Pinging) return;
            Pinging = true;
            Ping = null;
            Notify();
            Task.Run(async () =>
            {
                var times = new List<long>();
                int sent = 4;
                using (var p = new System.Net.NetworkInformation.Ping())
                {
                    for (int i = 0; i < sent; i++)
                    {
                        try
                        {
                            var r = await p.SendPingAsync("1.1.1.1", 2000);
                            if (r.Status == IPStatus.Success) times.Add(r.RoundtripTime);
                        }
                        catch { }
                        await Task.Delay(250);
                    }
                }
                string result = times.Count == 0 ? "No reply"
                    : $"{times.Average():0} ms average · {(sent - times.Count) * 100 / sent}% packet loss";
                Application.Current?.Dispatcher.BeginInvoke(new Action(() => { Ping = result; Pinging = false; Notify(); }));
            });
        }

        // ---------- Bluetooth batteries ----------

        public static List<BTDevice> Devices = new List<BTDevice>();
        static bool readingDevices;
        const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";

        public static void RefreshDevices()
        {
            if (readingDevices) return;
            readingDevices = true;
            Task.Run(async () =>
            {
                var list = new List<BTDevice>();
                try
                {
                    var found = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(
                        "System.Devices.Present:=System.StructuredQueryType.Boolean#True",
                        new[] { BatteryKey },
                        Windows.Devices.Enumeration.DeviceInformationKind.Device);
                    foreach (var d in found)
                    {
                        if (!d.Properties.TryGetValue(BatteryKey, out object v) || v == null) continue;
                        int level = Convert.ToInt32(v);
                        if (level <= 0 || level > 100 || string.IsNullOrWhiteSpace(d.Name)) continue;
                        if (list.Any(x => x.Name == d.Name)) continue;
                        list.Add(new BTDevice { Name = d.Name, Level = level });
                    }
                }
                catch { }
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    readingDevices = false;
                    Devices = list.OrderBy(x => x.Name).ToList();
                    Notify();
                }));
            });
        }

        // ---------- Copy text from screen (OCR) ----------

        public static bool OcrBusy;

        public static void CopyTextFromScreen()
        {
            if (OcrBusy) return;
            OcrBusy = true;
            Tools.NotifyChanged();
            Overlay.SelectRegion(async bmp =>
            {
                string text = null;
                if (bmp != null)
                {
                    try { text = await Ocr.Recognize(bmp); } catch { }
                    bmp.Dispose();
                }
                OcrBusy = false;
                Tools.NotifyChanged();
                if (bmp == null) return;
                if (string.IsNullOrWhiteSpace(text)) { Hud.Show("⌕", "No text found"); return; }
                try { Clipboard.SetText(text); } catch { }
                Hud.Show("⌕", "Text copied");
            });
        }

        // ---------- Clean-up ----------

        static bool Confirm(string title, string text, string button)
        {
            var r = MessageBox.Show(text + "\n\nContinue: " + button + "?", title, MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            return r == MessageBoxResult.OK;
        }

        public static void EmptyRecycleBin()
        {
            var info = new Native.SHQUERYRBINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.SHQUERYRBINFO>() };
            Native.SHQueryRecycleBin(null, ref info);
            if (info.i64NumItems == 0) { Hud.Show("🗑", "Recycle Bin is already empty"); return; }
            long n = info.i64NumItems;
            if (!Confirm("Empty the Recycle Bin?",
                $"{n} item{(n == 1 ? "" : "s")} ({Ui.Bytes(info.i64Size)}) will be deleted for good. This can't be undone.",
                "Empty Recycle Bin")) return;
            Native.SHEmptyRecycleBin(IntPtr.Zero, null, Native.SHERB_NOCONFIRMATION | Native.SHERB_NOPROGRESSUI | Native.SHERB_NOSOUND);
            Hud.Show("🗑", "Recycle Bin emptied");
        }

        /// Moves files that arrived in Downloads more than N days ago to the Recycle Bin (you can restore them).
        public static void CleanDownloads()
        {
            string dir = Native.KnownFolder(Native.FOLDERID_Downloads)
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (!Directory.Exists(dir)) { Hud.Show("⚠", "Can't read Downloads"); return; }
            int days = Prefs.Current.DownloadsDays;
            var cutoff = DateTime.Now.AddDays(-days);
            var old = new List<FileSystemInfo>();
            long bytes = 0;
            foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                try
                {
                    if ((e.Attributes & FileAttributes.Hidden) != 0) continue;
                    // Creation time is when the file arrived in Downloads.
                    var added = e.CreationTime > e.LastWriteTime ? e.CreationTime : e.LastWriteTime;
                    if (added >= cutoff) continue;
                    old.Add(e);
                    if (e is FileInfo f) bytes += f.Length;
                }
                catch { }
            }
            if (old.Count == 0) { Hud.Show("🧹", $"Nothing older than {days} days"); return; }
            string examples = string.Join("\n", old.Take(5).Select(o => o.Name)) + (old.Count > 5 ? "\n…" : "");
            if (!Confirm($"Move {old.Count} old download{(old.Count == 1 ? "" : "s")} to the Recycle Bin?",
                $"These arrived more than {days} days ago ({Ui.Bytes(bytes)}). You can restore them from the Recycle Bin.\n\n{examples}",
                "Move to Recycle Bin")) return;
            int moved = 0;
            foreach (var o in old)
            {
                try
                {
                    if (o is DirectoryInfo)
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(o.FullName, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    else
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(o.FullName, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    moved++;
                }
                catch { }
            }
            Hud.Show("🧹", $"Moved {moved} to Recycle Bin");
        }

        public static void FlushDns()
        {
            bool ok = false;
            try { ok = Native.DnsFlushResolverCache(); } catch { }
            Hud.Show("🌐", ok ? "DNS cache cleared" : "Couldn't clear the DNS cache");
        }
    }
}
