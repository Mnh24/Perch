// KeyTools — window snapping, language per app, Fix Layout (wrong-layout fixer) and text snippets.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace Perch
{
    public static class SnapKeyOptions
    {
        public static readonly (string id, string label, string shortLabel)[] All =
        {
            ("ctrlAlt", "Ctrl + Alt + arrows", "Ctrl+Alt"),
            ("altWin", "Alt + Win + arrows", "Alt+Win"),
            ("alt", "Alt + arrows", "Alt"),
        };

        public static string Short(string id) => All.FirstOrDefault(a => a.id == id).shortLabel ?? "Ctrl+Alt";

        public static bool Matches(string id, HashSet<string> mods)
        {
            var m = new HashSet<string>(mods);
            m.Remove("shift");
            switch (id)
            {
                case "altWin": return m.SetEquals(new[] { "alt", "win" });
                case "alt": return m.SetEquals(new[] { "alt" });
                default: return m.SetEquals(new[] { "ctrl", "alt" });
            }
        }
    }

    public static class KeyTools
    {
        static string typed = "";
        static Native.WinEventProc fgProc;
        static IntPtr fgHook;
        public static event Action Changed;

        public static void Start()
        {
            fgProc = ForegroundChanged;
            fgHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, fgProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        }

        public static void NotifyChanged() => Changed?.Invoke();

        public static void ResetTyped() => typed = "";

        // ---------- Language per app ----------

        static string AppKey(IntPtr hwnd)
        {
            uint pid = Native.WindowPid(hwnd);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return null;
            string path = Native.ProcessPath(pid);
            return path == null ? null : Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        }

        /// The last window in front that wasn't one of Perch's own.
        public static IntPtr LastExternal;

        static void ForegroundChanged(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            typed = "";
            if (hwnd != IntPtr.Zero && Native.WindowPid(hwnd) != (uint)Environment.ProcessId) LastExternal = hwnd;
            var p = Prefs.Current;
            if (!p.AppLanguageOn) return;
            string app = AppKey(hwnd);
            if (app == null || !p.AppLanguages.TryGetValue(app, out string id)) return;
            var lang = Langs.Languages.FirstOrDefault(l => l.Id == id);
            if (lang == null) return;
            // Give the app a moment to finish activating before asking it to switch.
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                if (Native.GetForegroundWindow() != hwnd) return;
                if (Langs.CurrentId != lang.Id) { Langs.ApplyLayout(lang.Hkl); Langs.CurrentId = lang.Id; Langs.Refresh(); }
            };
            t.Start();
        }

        /// Remembers the language picked for the app in front.
        public static void LanguageChanged(string id)
        {
            var p = Prefs.Current;
            if (!p.AppLanguageOn) return;
            IntPtr target = Langs.TargetWindow();
            string app = AppKey(target);
            if (app == null || app == "explorer" && Native.ClassName(target) == "Shell_TrayWnd") return;
            if (p.AppLanguages.TryGetValue(app, out string old) && old == id) return;
            p.AppLanguages[app] = id;
            Prefs.Save();
            Changed?.Invoke();
        }

        public static void ForgetAppLanguages()
        {
            Prefs.Current.AppLanguages.Clear();
            Prefs.Save();
            Changed?.Invoke();
        }

        public static string AppName(string key)
        {
            try
            {
                var proc = Process.GetProcessesByName(key).FirstOrDefault();
                string path = proc == null ? null : Native.ProcessPath((uint)proc.Id);
                if (path != null)
                {
                    var desc = FileVersionInfo.GetVersionInfo(path).FileDescription;
                    if (!string.IsNullOrWhiteSpace(desc)) return desc.Trim();
                }
            }
            catch { }
            return key.Length > 0 ? char.ToUpper(key[0]) + key.Substring(1) : key;
        }

        // ---------- Key handling (called from the keyboard hook) ----------

        /// Returns true when the key was one of our shortcuts (it's swallowed then).
        public static bool HandleKey(int vk, uint scan, HashSet<string> mods)
        {
            var p = Prefs.Current;

            // Window snapping
            if (p.SnapOn && SnapKeyOptions.Matches(p.SnapKeys, mods))
            {
                bool shift = mods.Contains("shift");
                SnapAction? a = null;
                switch (vk)
                {
                    case Hooks.VK_LEFT: a = shift ? SnapAction.PreviousDisplay : SnapAction.Left; break;
                    case Hooks.VK_RIGHT: a = shift ? SnapAction.NextDisplay : SnapAction.Right; break;
                    case Hooks.VK_UP: a = shift ? SnapAction.Top : SnapAction.Maximize; break;
                    case Hooks.VK_DOWN: a = shift ? SnapAction.Bottom : SnapAction.Restore; break;
                    case Hooks.VK_RETURN: a = SnapAction.Center; break;
                }
                if (a.HasValue)
                {
                    var act = a.Value;
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() => WindowSnap.Apply(act)));
                    return true;
                }
            }

            // Fix text typed in the wrong layout: Win + Alt + T
            if (p.FixLayoutOn && vk == 0x54 && mods.SetEquals(new[] { "alt", "win" }))
            {
                Application.Current?.Dispatcher.BeginInvoke(new Action(LayoutFixer.FixSelection));
                return true;
            }

            // Snippets: remember typed characters and expand when the end matches a code.
            bool altGr = Hooks.IsDown(Hooks.VK_RMENU);
            if ((mods.Contains("ctrl") && !altGr) || mods.Contains("win") || (mods.Contains("alt") && !altGr)) { typed = ""; return false; }
            switch (vk)
            {
                case Hooks.VK_BACK: if (typed.Length > 0) typed = typed.Substring(0, typed.Length - 1); return false;
                case Hooks.VK_RETURN: case Hooks.VK_TAB: case Hooks.VK_ESCAPE: case Hooks.VK_LEFT: case Hooks.VK_RIGHT:
                case Hooks.VK_UP: case Hooks.VK_DOWN: case Hooks.VK_HOME: case Hooks.VK_END: case Hooks.VK_DELETE:
                    typed = ""; return false;
            }
            if (!p.SnippetsOn) return false;
            string chars = CharsFor(vk, scan);
            if (string.IsNullOrEmpty(chars) || char.IsControl(chars[0])) return false;
            typed += chars;
            if (typed.Length > 64) typed = typed.Substring(typed.Length - 64);
            var sn = p.Snippets.FirstOrDefault(s => !string.IsNullOrEmpty(s.Trigger) && typed.EndsWith(s.Trigger, StringComparison.Ordinal));
            if (sn != null)
            {
                typed = "";
                int deleteCount = sn.Trigger.Length - 1;   // the last character hasn't reached the app: we swallow it
                string text = Snippets.Fill(sn.Text);
                Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    Typist.Backspace(deleteCount);
                    Typist.Type(text);
                }));
                return true;
            }
            return false;
        }

        /// The character(s) a key produces on the layout of the app in front, without disturbing dead keys.
        static string CharsFor(int vk, uint scan)
        {
            var state = new byte[256];
            if (Hooks.IsDown(Hooks.VK_SHIFT)) state[Hooks.VK_SHIFT] = 0x80;
            if (Hooks.IsDown(Hooks.VK_RMENU)) { state[Hooks.VK_CONTROL] = 0x80; state[Hooks.VK_MENU] = 0x80; }
            if ((Native.GetKeyState(Hooks.VK_CAPITAL) & 1) != 0) state[Hooks.VK_CAPITAL] = 0x01;
            var sb = new StringBuilder(8);
            int n = Native.ToUnicodeEx((uint)vk, scan, state, sb, sb.Capacity, 0x4, Langs.ForegroundLayout());
            return n > 0 ? sb.ToString(0, Math.Min(n, sb.Length)) : null;
        }
    }

    public static class Snippets
    {
        /// Fills the placeholders {date}, {time} and {clipboard}.
        public static string Fill(string text)
        {
            string clip = "";
            try { if (Clipboard.ContainsText()) clip = Clipboard.GetText(); } catch { }
            return (text ?? "")
                .Replace("{date}", DateTime.Now.ToString("D"))
                .Replace("{time}", DateTime.Now.ToString("t"))
                .Replace("{clipboard}", clip);
        }
    }

    // ---------- Window snapping ----------

    public enum SnapAction { Left, Right, Top, Bottom, Maximize, Center, Restore, NextDisplay, PreviousDisplay }

    public static class WindowSnap
    {
        static readonly Dictionary<IntPtr, Native.RECT> previous = new Dictionary<IntPtr, Native.RECT>();

        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out Native.RECT rect, int size);
        const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

        static bool Snappable(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            string c = Native.ClassName(h);
            return c != "Progman" && c != "WorkerW" && c != "Shell_TrayWnd" && c != "Shell_SecondaryTrayWnd";
        }

        static List<Native.MONITORINFOEX> Monitors()
        {
            var list = new List<Native.MONITORINFOEX>();
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr m, IntPtr hdc, ref Native.RECT r, IntPtr d) =>
            {
                var mi = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
                if (Native.GetMonitorInfo(m, ref mi)) list.Add(mi);
                return true;
            }, IntPtr.Zero);
            return list.OrderBy(m => m.rcMonitor.Left).ThenBy(m => m.rcMonitor.Top).ToList();
        }

        /// Sets the visible frame of a window (Windows 10/11 windows have invisible resize borders).
        static void SetFrame(IntPtr h, Native.RECT target)
        {
            Native.GetWindowRect(h, out var win);
            int l = 0, t = 0, r = 0, b = 0;
            if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out var frame, Marshal.SizeOf<Native.RECT>()) == 0)
            {
                l = frame.Left - win.Left; t = frame.Top - win.Top; r = win.Right - frame.Right; b = win.Bottom - frame.Bottom;
            }
            Native.SetWindowPos(h, IntPtr.Zero, target.Left - l, target.Top - t, target.Width + l + r, target.Height + t + b,
                Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }

        static Native.RECT Frame(IntPtr h)
        {
            if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out var frame, Marshal.SizeOf<Native.RECT>()) == 0) return frame;
            Native.GetWindowRect(h, out var r);
            return r;
        }

        public static void Apply(SnapAction action)
        {
            IntPtr h = Native.GetAncestor(Native.GetForegroundWindow(), 2);
            if (!Snappable(h)) return;
            if (action == SnapAction.Maximize)
            {
                previous[h] = Frame(h);
                Native.ShowWindow(h, Native.SW_MAXIMIZE);
                return;
            }
            if (Native.IsZoomed(h) || Native.IsIconic(h)) Native.ShowWindow(h, Native.SW_RESTORE);
            var cur = Frame(h);
            var mons = Monitors();
            if (mons.Count == 0) return;
            IntPtr hmon = Native.MonitorFromWindow(h, Native.MONITOR_DEFAULTTONEAREST);
            var mi = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
            Native.GetMonitorInfo(hmon, ref mi);
            var a = mi.rcWork;
            Native.RECT target;
            switch (action)
            {
                case SnapAction.Left: target = new Native.RECT(a.Left, a.Top, a.Left + a.Width / 2, a.Bottom); break;
                case SnapAction.Right: target = new Native.RECT(a.Left + a.Width / 2, a.Top, a.Right, a.Bottom); break;
                case SnapAction.Top: target = new Native.RECT(a.Left, a.Top, a.Right, a.Top + a.Height / 2); break;
                case SnapAction.Bottom: target = new Native.RECT(a.Left, a.Top + a.Height / 2, a.Right, a.Bottom); break;
                case SnapAction.Center:
                    {
                        int w = Math.Min(cur.Width, a.Width), ht = Math.Min(cur.Height, a.Height);
                        int x = a.Left + (a.Width - w) / 2, y = a.Top + (a.Height - ht) / 2;
                        target = new Native.RECT(x, y, x + w, y + ht);
                        break;
                    }
                case SnapAction.Restore:
                    if (!previous.TryGetValue(h, out target)) return;
                    previous.Remove(h);
                    SetFrame(h, target);
                    return;
                default:
                    {
                        int i = mons.FindIndex(m => m.szDevice == mi.szDevice);
                        if (mons.Count < 2 || i < 0) return;
                        var next = mons[(i + (action == SnapAction.NextDisplay ? 1 : mons.Count - 1)) % mons.Count].rcWork;
                        double sx = (double)next.Width / a.Width, sy = (double)next.Height / a.Height;
                        int x = next.Left + (int)((cur.Left - a.Left) * sx), y = next.Top + (int)((cur.Top - a.Top) * sy);
                        int w = Math.Min(next.Width, (int)(cur.Width * sx)), ht = Math.Min(next.Height, (int)(cur.Height * sy));
                        target = new Native.RECT(x, y, x + w, y + ht);
                        break;
                    }
            }
            if (!previous.ContainsKey(h)) previous[h] = cur;
            SetFrame(h, target);
        }
    }

    // ---------- Wrong-layout fixer ----------

    public static class LayoutFixer
    {
        static readonly int[] Keys = Enumerable.Range(0x30, 10).Concat(Enumerable.Range(0x41, 26))
            .Concat(new[] { 0xBA, 0xBB, 0xBC, 0xBD, 0xBE, 0xBF, 0xC0, 0xDB, 0xDC, 0xDD, 0xDE, 0xDF, 0xE2 }).ToArray();

        /// Character produced by each key (plain and with Shift) on a keyboard layout.
        static Dictionary<char, (int vk, bool shift)> KeyMap(IntPtr hkl)
        {
            var map = new Dictionary<char, (int, bool)>();
            var sb = new StringBuilder(8);
            foreach (bool shift in new[] { false, true })
            {
                var state = new byte[256];
                if (shift) state[Hooks.VK_SHIFT] = 0x80;
                foreach (int vk in Keys)
                {
                    sb.Clear();
                    uint scan = Native.MapVirtualKeyEx((uint)vk, 0, hkl);
                    int n = Native.ToUnicodeEx((uint)vk, scan, state, sb, sb.Capacity, 0x4, hkl);
                    if (n == 1 && sb.Length >= 1)
                    {
                        char c = sb[0];
                        if (!char.IsWhiteSpace(c) && !char.IsControl(c) && !map.ContainsKey(c)) map[c] = (vk, shift);
                    }
                }
            }
            return map;
        }

        /// Converts text between the layout it most likely came from and the one it was meant for.
        public static (string text, InputLang lang)? Convert(string text)
        {
            var langs = Langs.Languages.Select(l => (lang: l, map: KeyMap(l.Hkl))).Where(x => x.map.Count > 0).ToList();
            if (langs.Count < 2) return null;
            int Score(Dictionary<char, (int, bool)> m) =>
                text.Count(c => m.ContainsKey(c) && !langs.All(x => x.map.ContainsKey(c)));
            var from = langs.OrderByDescending(x => Score(x.map)).First();
            var to = langs.FirstOrDefault(x => x.lang.Id == Langs.CurrentId && x.lang.Id != from.lang.Id);
            if (to.lang == null) to = langs.First(x => x.lang.Id != from.lang.Id);
            var reverse = new Dictionary<(int, bool), char>();
            foreach (var kv in to.map) if (!reverse.ContainsKey(kv.Value)) reverse[kv.Value] = kv.Key;
            var sb = new StringBuilder();
            foreach (char c in text)
            {
                if (from.map.TryGetValue(c, out var key) && reverse.TryGetValue(key, out char t)) sb.Append(t);
                else sb.Append(c);
            }
            return (sb.ToString(), to.lang);
        }

        /// Copies the selected text, converts it and pastes it back, then switches to the right language.
        public static void FixSelection()
        {
            IDataObject saved = null;
            string savedText = null;
            try
            {
                if (Clipboard.ContainsText()) savedText = Clipboard.GetText();
                else saved = Clipboard.GetDataObject();
            }
            catch { }
            uint before = ClipHistory.Sequence();
            ClipHistory.Suppress(1.5);
            Typist.Ctrl(0x43);
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            t.Tick += (s, e) =>
            {
                t.Stop();
                string text = null;
                try { if (ClipHistory.Sequence() != before && Clipboard.ContainsText()) text = Clipboard.GetText(); } catch { }
                if (string.IsNullOrEmpty(text)) { Hud.Show("⌨", "Select the text first"); return; }
                var r = Convert(text);
                if (r == null) { Hud.Show("⌨", "Needs two keyboard layouts"); return; }
                ClipHistory.Suppress(1.5);
                try { Clipboard.SetText(r.Value.text); } catch { }
                Typist.Ctrl(0x56);
                Langs.Select(r.Value.lang, true);
                var restore = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
                restore.Tick += (s2, e2) =>
                {
                    restore.Stop();
                    ClipHistory.Suppress(1.0);
                    try
                    {
                        if (savedText != null) Clipboard.SetText(savedText);
                        else if (saved != null) Clipboard.SetDataObject(saved, true);
                    }
                    catch { }
                };
                restore.Start();
            };
            t.Start();
        }
    }
}
