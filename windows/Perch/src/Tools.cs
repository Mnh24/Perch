// Tools — the Quick Tools: keep awake, dark mode, Night Light, mic mute, taskbar, desktop icons, colour picker,
// eject, lock, screen off, screen saver, speed test, and the switches for the keyboard tools.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Perch
{
    public enum ToolKind
    {
        KeepAwake, DarkMode, NightLight, Mic, Taskbar, Icons, Color, Eject, Lock, Sleep, Screensaver, Speed,
        Snap, AppLanguage, FixLayout, Snippets, MouseScroll, Ocr, Timer, Trash, Downloads, Dns,
    }

    public static class ToolInfo
    {
        public static string Title(ToolKind k)
        {
            switch (k)
            {
                case ToolKind.KeepAwake: return "Keep Awake";
                case ToolKind.DarkMode: return "Dark Mode";
                case ToolKind.NightLight: return "Night Light";
                case ToolKind.Mic: return "Mute Mic";
                case ToolKind.Taskbar: return "Hide Taskbar";
                case ToolKind.Icons: return "Hide Icons";
                case ToolKind.Color: return "Color Pick";
                case ToolKind.Eject: return "Eject Disks";
                case ToolKind.Lock: return "Lock";
                case ToolKind.Sleep: return "Screen Off";
                case ToolKind.Screensaver: return "Screensaver";
                case ToolKind.Speed: return "Speed Test";
                case ToolKind.Snap: return "Snap Windows";
                case ToolKind.AppLanguage: return "App Language";
                case ToolKind.FixLayout: return "Fix Layout";
                case ToolKind.Snippets: return "Snippets";
                case ToolKind.MouseScroll: return "Mouse Scroll";
                case ToolKind.Ocr: return "Copy Text";
                case ToolKind.Timer: return "Timer";
                case ToolKind.Trash: return "Empty Bin";
                case ToolKind.Downloads: return "Clean Downloads";
                default: return "Flush DNS";
            }
        }

        public static string Glyph_(ToolKind k)
        {
            switch (k)
            {
                case ToolKind.KeepAwake: return Glyph.Coffee;
                case ToolKind.DarkMode: return Glyph.Moon;
                case ToolKind.NightLight: return Glyph.Sun;
                case ToolKind.Mic: return Glyph.Mic;
                case ToolKind.Taskbar: return Glyph.Taskbar;
                case ToolKind.Icons: return Glyph.EyeOff;
                case ToolKind.Color: return Glyph.Palette;
                case ToolKind.Eject: return Glyph.Eject;
                case ToolKind.Lock: return Glyph.Lock;
                case ToolKind.Sleep: return Glyph.Monitor;
                case ToolKind.Screensaver: return Glyph.Sparkle;
                case ToolKind.Speed: return Glyph.Speed;
                case ToolKind.Snap: return Glyph.Snap;
                case ToolKind.AppLanguage: return Glyph.Globe;
                case ToolKind.FixLayout: return Glyph.Keyboard;
                case ToolKind.Snippets: return Glyph.Edit;
                case ToolKind.MouseScroll: return Glyph.Mouse;
                case ToolKind.Ocr: return Glyph.Copy;
                case ToolKind.Timer: return Glyph.Timer;
                case ToolKind.Trash: return Glyph.Delete;
                case ToolKind.Downloads: return Glyph.Download;
                default: return Glyph.Refresh;
            }
        }

        public static string About(ToolKind k)
        {
            switch (k)
            {
                case ToolKind.KeepAwake: return "Stops your PC from going to sleep while it's on.";
                case ToolKind.DarkMode: return "Switches Windows and your apps between Light and Dark mode.";
                case ToolKind.NightLight: return "Makes the screen warmer (more yellow) to be easier on your eyes.";
                case ToolKind.Mic: return "Mutes the default microphone so nothing can hear you.";
                case ToolKind.Taskbar: return "Hides the taskbar until you move the pointer to the screen edge.";
                case ToolKind.Icons: return "Hides the files and folders on your desktop.";
                case ToolKind.Color: return "Click anywhere on screen to copy that pixel's colour.";
                case ToolKind.Eject: return "Safely ejects USB drives, SD cards and mounted disk images.";
                case ToolKind.Lock: return "Locks the PC right away.";
                case ToolKind.Sleep: return "Turns the displays off right away. Move the mouse to wake them.";
                case ToolKind.Screensaver: return "Starts your screen saver.";
                case ToolKind.Speed: return "Measures your internet speed (download, upload and latency) with Cloudflare's speed test.";
                case ToolKind.Snap: return "Move windows with the keyboard: halves, maximize, center, and to the other monitor.";
                case ToolKind.AppLanguage: return "Remembers the keyboard language you use in each app and switches to it when you go back to that app.";
                case ToolKind.FixLayout: return "Typed in the wrong language? Select the text and press the shortcut to convert it to the other keyboard layout.";
                case ToolKind.Snippets: return "Type a short code (like ;date) anywhere and it's replaced with your saved text.";
                case ToolKind.MouseScroll: return "Reverses the wheel of a normal mouse (natural scrolling), while the touchpad keeps its own direction.";
                case ToolKind.Ocr: return "Drag over any part of the screen and the text in it is copied, even from pictures and videos.";
                case ToolKind.Timer: return "A countdown that plays a sound and shows a notification when it ends.";
                case ToolKind.Trash: return "Empties the Recycle Bin, after asking you first.";
                case ToolKind.Downloads: return "Moves old files from Downloads to the Recycle Bin, after showing you what will move.";
                default: return "Clears the DNS cache, which can fix websites that won't load.";
            }
        }

        /// Tools that need the dashboard out of the way first.
        public static bool NeedsFullScreen(ToolKind k) =>
            k == ToolKind.Color || k == ToolKind.Lock || k == ToolKind.Sleep || k == ToolKind.Screensaver || k == ToolKind.Ocr
            || k == ToolKind.Trash || k == ToolKind.Downloads || k == ToolKind.Dns;
    }

    public static class Tools
    {
        public static event Action Changed;
        public static ToolKind? Selected;
        public static bool Editing;

        public static bool KeepAwake;
        static DateTime? awakeUntil;
        public static string AwakeLeft;
        public static bool MicMuted;
        public static bool DarkMode;
        public static bool TaskbarHidden;
        public static bool IconsHidden;
        public static string LastColor;
        public static bool SpeedRunning;
        public static string SpeedResult;
        static DispatcherTimer awakeTimer;

        public static void NotifyChanged() => Changed?.Invoke();

        public static bool IsHidden(ToolKind k) => Prefs.Current.HiddenTools.Contains(k.ToString());

        public static void SetHidden(ToolKind k, bool hidden)
        {
            var l = Prefs.Current.HiddenTools;
            l.Remove(k.ToString());
            if (hidden) l.Add(k.ToString());
            Prefs.Save();
            Changed?.Invoke();
        }

        public static void Edit(ToolKind k) { Selected = Selected == k ? (ToolKind?)null : k; Changed?.Invoke(); }

        public static void Refresh()
        {
            MicMuted = Audio.MicMuted();
            DarkMode = ReadDarkMode();
            TaskbarHidden = ReadTaskbarAutoHide();
            IconsHidden = !DesktopIconsVisible();
            Changed?.Invoke();
        }

        public static bool IsOn(ToolKind k)
        {
            var p = Prefs.Current;
            switch (k)
            {
                case ToolKind.KeepAwake: return KeepAwake;
                case ToolKind.DarkMode: return DarkMode;
                case ToolKind.NightLight: return p.NightOn;
                case ToolKind.Mic: return MicMuted;
                case ToolKind.Taskbar: return TaskbarHidden;
                case ToolKind.Icons: return IconsHidden;
                case ToolKind.Speed: return SpeedRunning;
                case ToolKind.Snap: return p.SnapOn;
                case ToolKind.AppLanguage: return p.AppLanguageOn;
                case ToolKind.FixLayout: return p.FixLayoutOn;
                case ToolKind.Snippets: return p.SnippetsOn;
                case ToolKind.MouseScroll: return p.ReverseMouse;
                case ToolKind.Timer: return Extras.TimerRunning;
                default: return false;
            }
        }

        public static void Perform(ToolKind k)
        {
            var p = Prefs.Current;
            switch (k)
            {
                case ToolKind.KeepAwake: ToggleKeepAwake(); break;
                case ToolKind.DarkMode: ToggleDarkMode(); break;
                case ToolKind.NightLight: p.NightOn = !p.NightOn; Prefs.Save(); Displays.ApplyGamma(); break;
                case ToolKind.Mic: Audio.SetMicMuted(!Audio.MicMuted()); MicMuted = Audio.MicMuted(); break;
                case ToolKind.Taskbar: SetTaskbarAutoHide(!ReadTaskbarAutoHide()); TaskbarHidden = ReadTaskbarAutoHide(); break;
                case ToolKind.Icons: ToggleDesktopIcons(); break;
                case ToolKind.Color: Overlay.PickColor(); break;
                case ToolKind.Eject: EjectDisks(); break;
                case ToolKind.Lock: Native.LockWorkStation(); break;
                case ToolKind.Sleep: SleepDisplays(); break;
                case ToolKind.Screensaver: StartScreenSaver(); break;
                case ToolKind.Speed: RunSpeedTest(); break;
                case ToolKind.Snap: p.SnapOn = !p.SnapOn; Prefs.Save(); break;
                case ToolKind.AppLanguage: p.AppLanguageOn = !p.AppLanguageOn; Prefs.Save(); break;
                case ToolKind.FixLayout: p.FixLayoutOn = !p.FixLayoutOn; Prefs.Save(); break;
                case ToolKind.Snippets: p.SnippetsOn = !p.SnippetsOn; Prefs.Save(); break;
                case ToolKind.MouseScroll: p.ReverseMouse = !p.ReverseMouse; Prefs.Save(); break;
                case ToolKind.Ocr: Extras.CopyTextFromScreen(); break;
                case ToolKind.Timer: Extras.ToggleTimer(); break;
                case ToolKind.Trash: Extras.EmptyRecycleBin(); break;
                case ToolKind.Downloads: Extras.CleanDownloads(); break;
                case ToolKind.Dns: Extras.FlushDns(); break;
            }
            Changed?.Invoke();
        }

        // ---------- Keep awake ----------

        public static void ToggleKeepAwake()
        {
            if (KeepAwake) StopKeepAwake(); else StartKeepAwake();
        }

        static void StartKeepAwake()
        {
            uint flags = Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED;
            if (Prefs.Current.AwakeDisplay) flags |= Native.ES_DISPLAY_REQUIRED;
            Native.SetThreadExecutionState(flags);
            KeepAwake = true;
            int m = Prefs.Current.AwakeMinutes;
            awakeUntil = m > 0 ? DateTime.Now.AddMinutes(m) : (DateTime?)null;
            if (awakeTimer == null)
            {
                awakeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
                awakeTimer.Tick += (s, e) => UpdateAwakeLeft();
            }
            awakeTimer.Start();
            UpdateAwakeLeft();
        }

        static void StopKeepAwake()
        {
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
            KeepAwake = false;
            awakeUntil = null;
            AwakeLeft = null;
            awakeTimer?.Stop();
            Changed?.Invoke();
        }

        public static void RestartKeepAwake() { if (KeepAwake) { StopKeepAwake(); StartKeepAwake(); } }

        static void UpdateAwakeLeft()
        {
            if (awakeUntil == null) { AwakeLeft = null; Changed?.Invoke(); return; }
            var left = awakeUntil.Value - DateTime.Now;
            if (left <= TimeSpan.Zero) { StopKeepAwake(); return; }
            int mins = (int)Math.Ceiling(left.TotalMinutes);
            AwakeLeft = mins >= 60 ? $"{mins / 60}h {mins % 60}m left" : $"{mins}m left";
            Changed?.Invoke();
        }

        public static string DurationText(int minutes) =>
            minutes == 0 ? "Until turned off" : minutes < 60 ? $"{minutes} minutes" : minutes == 60 ? "1 hour" : $"{minutes / 60} hours";

        // ---------- Dark mode ----------

        const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        static bool ReadDarkMode()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
                return (k?.GetValue("AppsUseLightTheme") as int?) == 0;
            }
            catch { return false; }
        }

        public static void ToggleDarkMode()
        {
            bool dark = !ReadDarkMode();
            try
            {
                using var k = Registry.CurrentUser.CreateSubKey(PersonalizeKey);
                k.SetValue("AppsUseLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
                k.SetValue("SystemUsesLightTheme", dark ? 0 : 1, RegistryValueKind.DWord);
            }
            catch { }
            Native.SendMessageTimeout(Native.HWND_BROADCAST, Native.WM_SETTINGCHANGE, IntPtr.Zero, "ImmersiveColorSet", 2, 1000, out _);
            DarkMode = dark;
        }

        // ---------- Taskbar ----------

        static bool ReadTaskbarAutoHide()
        {
            var d = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>() };
            long state = (long)Native.SHAppBarMessage(Native.ABM_GETSTATE, ref d);
            return (state & Native.ABS_AUTOHIDE) != 0;
        }

        static void SetTaskbarAutoHide(bool hide)
        {
            var d = new Native.APPBARDATA
            {
                cbSize = Marshal.SizeOf<Native.APPBARDATA>(),
                hWnd = Native.FindWindow("Shell_TrayWnd", null),
                lParam = new IntPtr(hide ? Native.ABS_AUTOHIDE : Native.ABS_ALWAYSONTOP),
            };
            Native.SHAppBarMessage(Native.ABM_SETSTATE, ref d);
        }

        // ---------- Desktop icons ----------

        static IntPtr DefView()
        {
            IntPtr progman = Native.FindWindow("Progman", null);
            IntPtr view = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (view != IntPtr.Zero) return view;
            IntPtr found = IntPtr.Zero;
            Native.EnumWindows((h, l) =>
            {
                if (Native.ClassName(h) != "WorkerW") return true;
                var v = Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (v != IntPtr.Zero) { found = v; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        static bool DesktopIconsVisible()
        {
            IntPtr view = DefView();
            IntPtr list = Native.FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
            return list == IntPtr.Zero || Native.IsWindowVisible(list);
        }

        static void ToggleDesktopIcons()
        {
            IntPtr view = DefView();
            if (view == IntPtr.Zero) return;
            Native.SendMessage(view, Native.WM_COMMAND, new IntPtr(0x7402), IntPtr.Zero);
            Thread.Sleep(80);
            IconsHidden = !DesktopIconsVisible();
        }

        // ---------- Screens ----------

        static void SleepDisplays()
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                Native.PostMessage(Native.HWND_BROADCAST, Native.WM_SYSCOMMAND, new IntPtr(Native.SC_MONITORPOWER), new IntPtr(2));
            };
            t.Start();
        }

        static void StartScreenSaver()
        {
            string scr = null;
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
                scr = k?.GetValue("SCRNSAVE.EXE") as string;
            }
            catch { }
            if (!string.IsNullOrEmpty(scr) && File.Exists(scr))
            {
                Shell.Run(scr, "/s");
                return;
            }
            Hud.Show("✦", "No screen saver is set");
            Shell.Run("control.exe", "desk.cpl,,@screensaver");
        }

        // ---------- Eject ----------

        static void EjectDisks()
        {
            var drives = DriveInfo.GetDrives().Where(d =>
            {
                try { return d.IsReady && (d.DriveType == DriveType.Removable || d.DriveType == DriveType.CDRom); } catch { return false; }
            }).ToList();
            if (drives.Count == 0) { Hud.Show("⏏", "Nothing to eject"); return; }
            int ok = 0;
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                dynamic shell = Activator.CreateInstance(shellType);
                dynamic computer = shell.NameSpace(17);   // This PC
                foreach (var d in drives)
                {
                    try
                    {
                        dynamic item = computer.ParseName(d.Name);
                        if (item != null) { item.InvokeVerb("Eject"); ok++; }
                    }
                    catch { }
                }
            }
            catch { }
            Hud.Show("⏏", ok > 0 ? $"Ejected {ok} disk{(ok == 1 ? "" : "s")}" : "Couldn't eject");
        }

        // ---------- Colour picker ----------

        public static void ColorPicked(Color c)
        {
            string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            string text;
            switch (Prefs.Current.ColorFormat)
            {
                case "rgb": text = $"rgb({c.R}, {c.G}, {c.B})"; break;
                case "hsl": var (h, s, l) = Hsl(c.R / 255.0, c.G / 255.0, c.B / 255.0); text = $"hsl({h}, {s}%, {l}%)"; break;
                case "wpf": text = $"Color.FromRgb({c.R}, {c.G}, {c.B})"; break;
                default: text = hex; break;
            }
            ClipHistory.Suppress(1.0);
            try { Clipboard.SetText(text); } catch { }
            LastColor = hex;
            Hud.Show("●", text + " copied");
            Changed?.Invoke();
        }

        public static (int, int, int) Hsl(double r, double g, double b)
        {
            double mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b));
            double l = (mx + mn) / 2, h = 0, s = 0;
            if (mx != mn)
            {
                double d = mx - mn;
                s = l > 0.5 ? d / (2 - mx - mn) : d / (mx + mn);
                if (mx == r) h = (g - b) / d + (g < b ? 6 : 0);
                else if (mx == g) h = (b - r) / d + 2;
                else h = (r - g) / d + 4;
                h /= 6;
            }
            return ((int)Math.Round(h * 360), (int)Math.Round(s * 100), (int)Math.Round(l * 100));
        }

        // ---------- Speed test ----------

        static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        public static void RunSpeedTest()
        {
            if (SpeedRunning) return;
            SpeedRunning = true;
            SpeedResult = null;
            Changed?.Invoke();
            int seconds = Prefs.Current.SpeedSeconds;
            Task.Run(async () =>
            {
                string text;
                try
                {
                    double latency = await Latency();
                    double down = await Measure(seconds * 0.55, false);
                    double up = await Measure(seconds * 0.45, true);
                    text = $"↓ {Mbps(down)} · ↑ {Mbps(up)} · {latency:0} ms";
                }
                catch { text = "Speed test failed"; }
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    SpeedRunning = false;
                    SpeedResult = text;
                    Changed?.Invoke();
                }));
            });
        }

        static string Mbps(double bytesPerSec) => (bytesPerSec * 8 / 1e6).ToString(bytesPerSec * 8 / 1e6 < 10 ? "0.0" : "0") + " Mbps";

        static async Task<double> Latency()
        {
            var times = new List<double>();
            for (int i = 0; i < 5; i++)
            {
                var sw = Stopwatch.StartNew();
                using var r = await http.GetAsync("https://speed.cloudflare.com/__down?bytes=0", HttpCompletionOption.ResponseHeadersRead);
                sw.Stop();
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            return times[times.Count / 2];
        }

        /// Several parallel transfers for the given time; returns bytes per second.
        static async Task<double> Measure(double seconds, bool upload)
        {
            long total = 0;
            var sw = Stopwatch.StartNew();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            var payload = new byte[4 * 1024 * 1024];
            new Random().NextBytes(payload);
            async Task Worker()
            {
                var buf = new byte[64 * 1024];
                while (!cts.IsCancellationRequested)
                {
                    try
                    {
                        if (upload)
                        {
                            using var content = new ByteArrayContent(payload);
                            using var r = await http.PostAsync("https://speed.cloudflare.com/__up", content, cts.Token);
                            Interlocked.Add(ref total, payload.Length);
                        }
                        else
                        {
                            using var r = await http.GetAsync("https://speed.cloudflare.com/__down?bytes=50000000", HttpCompletionOption.ResponseHeadersRead, cts.Token);
                            using var st = await r.Content.ReadAsStreamAsync(cts.Token);
                            int n;
                            while ((n = await st.ReadAsync(buf, 0, buf.Length, cts.Token)) > 0) Interlocked.Add(ref total, n);
                        }
                    }
                    catch { if (cts.IsCancellationRequested) break; await Task.Delay(200); }
                }
            }
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Worker()));
            return Interlocked.Read(ref total) / Math.Max(0.5, sw.Elapsed.TotalSeconds);
        }
    }
}
