// Languages — the keyboard layouts installed in Windows, switching between them, adding and removing
// them, and the popup that shows the new language.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Perch
{
    public class InputLang
    {
        public IntPtr Hkl;
        public string Id;        // hex HKL, stable while the layout is installed
        public string Name;      // e.g. "Arabic (101)"
        public string Short;     // e.g. "AR"
        public string Language;  // e.g. "Arabic (Iraq)"
        public string Tag;       // BCP-47 tag, e.g. "ar-IQ"
        public int LangId;
        public string Klid;      // keyboard layout id, e.g. "00000401"
    }

    public static class ShortcutModes
    {
        public static readonly string[] All = { "Ctrl + Alt", "Alt + Shift", "Ctrl + Shift" };

        /// Ctrl, Alt, Shift, Win are counted; Win is accepted in place of Ctrl or Alt.
        public static bool Matches(string mode, HashSet<string> m)
        {
            if (m.Count != 2) return false;
            switch (mode)
            {
                case "Alt + Shift": return m.Contains("shift") && (m.Contains("alt") || m.Contains("win"));
                case "Ctrl + Shift": return m.Contains("shift") && (m.Contains("ctrl") || m.Contains("win"));
                default: return !m.Contains("shift") && (m.Contains("ctrl") || m.Contains("win")) && (m.Contains("alt") || m.Contains("win"));
            }
        }
    }

    public static class Langs
    {
        public static List<InputLang> Languages = new List<InputLang>();
        public static string CurrentId = "";
        public static event Action Changed;

        public static InputLang Current => Languages.FirstOrDefault(l => l.Id == CurrentId);

        static string HklId(IntPtr hkl) => ((long)hkl).ToString("X");

        public static List<InputLang> Enabled()
        {
            int n = Native.GetKeyboardLayoutList(0, null);
            var arr = new IntPtr[Math.Max(n, 0)];
            if (n > 0) Native.GetKeyboardLayoutList(n, arr);
            return arr.Select(Make).ToList();
        }

        static InputLang Make(IntPtr hkl)
        {
            long v = (long)hkl;
            int langId = (int)(v & 0xFFFF);
            int device = (int)((v >> 16) & 0xFFFF);
            string klid = KlidFor(langId, device);
            CultureInfo ci = null;
            try { ci = new CultureInfo(langId); } catch { }
            string language = ci?.DisplayName ?? $"Language {langId:X4}";
            string layout = LayoutText(klid) ?? language;
            string shortCode = ci != null ? ci.TwoLetterISOLanguageName.ToUpperInvariant() : "??";
            if (shortCode.Length > 3) shortCode = shortCode.Substring(0, 3);
            // Sorani Kurdish reports "KU" too; show it the way Kurdish users expect.
            if (ci != null && ci.Name.StartsWith("ckb", StringComparison.OrdinalIgnoreCase)) shortCode = "KU";
            return new InputLang
            {
                Hkl = hkl, Id = HklId(hkl), Name = layout, Short = shortCode, Language = language,
                Tag = ci?.Name ?? "", LangId = langId, Klid = klid,
            };
        }

        /// The KLID (registry layout id) behind an HKL.
        static string KlidFor(int langId, int device)
        {
            if ((device & 0xF000) == 0xF000)
            {
                string layoutId = (device & 0x0FFF).ToString("X4");
                try
                {
                    using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Keyboard Layouts");
                    foreach (var name in root.GetSubKeyNames())
                    {
                        using var k = root.OpenSubKey(name);
                        if (string.Equals(k?.GetValue("Layout Id") as string, layoutId, StringComparison.OrdinalIgnoreCase))
                            return name.ToUpperInvariant();
                    }
                }
                catch { }
                return langId.ToString("X8");
            }
            if (device == 0) device = langId;
            return device.ToString("X8");
        }

        static string LayoutText(string klid)
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Keyboard Layouts\" + klid);
                var display = k?.GetValue("Layout Display Name") as string;
                if (!string.IsNullOrEmpty(display) && display.StartsWith("@"))
                {
                    var s = Shell.LoadIndirectString(display);
                    if (!string.IsNullOrEmpty(s)) return s;
                }
                return k?.GetValue("Layout Text") as string;
            }
            catch { return null; }
        }

        /// The app the language applies to: the one in front, or the one used last when Perch itself is in front.
        public static IntPtr TargetWindow()
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (Native.WindowPid(fg) == (uint)Environment.ProcessId && KeyTools.LastExternal != IntPtr.Zero) return KeyTools.LastExternal;
            return fg;
        }

        public static IntPtr ForegroundLayout()
        {
            uint tid = Native.GetWindowThreadProcessId(TargetWindow(), out _);
            return Native.GetKeyboardLayout(tid);
        }

        public static void Refresh()
        {
            Languages = Enabled();
            var cur = ForegroundLayout();
            // Our own windows (dashboard) report our thread's layout, which is what the user sees there too.
            string id = HklId(cur);
            if (Languages.Any(l => l.Id == id)) CurrentId = id;
            else if (CurrentId == "" && Languages.Count > 0) CurrentId = Languages[0].Id;
            Changed?.Invoke();
        }

        /// Called every half second: Windows has no global "layout changed" notification.
        public static void Poll()
        {
            var cur = HklId(ForegroundLayout());
            int n = Native.GetKeyboardLayoutList(0, null);
            if (cur != CurrentId && Languages.Any(l => l.Id == cur))
            {
                CurrentId = cur;
                Changed?.Invoke();
                KeyTools.LanguageChanged(cur);
            }
            else if (n != Languages.Count)
            {
                Refresh();
            }
        }

        public static void SwitchNext()
        {
            Refresh();
            if (Languages.Count < 2) return;
            int i = Languages.FindIndex(l => l.Id == CurrentId);
            Select(Languages[(i + 1) % Languages.Count], Prefs.Current.ShowHUD);
        }

        public static void Select(InputLang l, bool popup = false)
        {
            if (l == null) return;
            ApplyLayout(l.Hkl);
            CurrentId = l.Id;
            Changed?.Invoke();
            KeyTools.LanguageChanged(l.Id);
            if (popup) Hud.Show(l.Short, l.Name);
        }

        /// Asks the app in front (and its focused control) to use the layout.
        public static void ApplyLayout(IntPtr hkl)
        {
            IntPtr fg = TargetWindow();
            IntPtr focus = fg == Native.GetForegroundWindow() ? Native.FocusedWindow() : IntPtr.Zero;
            if (focus != IntPtr.Zero) Native.PostMessage(focus, Native.WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, hkl);
            if (fg != IntPtr.Zero && fg != focus) Native.PostMessage(fg, Native.WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, hkl);
            // Perch's own windows follow along, so its text boxes type in the same language.
            Native.PostMessage(Native.GetForegroundWindow(), Native.WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, hkl);
        }

        public static void RefreshSoon()
        {
            foreach (var ms in new[] { 400, 1500, 3500 })
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                t.Tick += (s, e) => { t.Stop(); Refresh(); };
                t.Start();
            }
        }

        // ---------- adding / removing (through Windows' language list) ----------

        public class AddableLang { public string Tag, Name, Native_; }

        public static List<AddableLang> Addable()
        {
            var have = new HashSet<string>(Languages.Select(l => l.Tag), StringComparer.OrdinalIgnoreCase);
            var haveIds = new HashSet<int>(Languages.Select(l => l.LangId));
            return CultureInfo.GetCultures(CultureTypes.SpecificCultures)
                .Where(c => !string.IsNullOrEmpty(c.Name) && !have.Contains(c.Name) && !haveIds.Contains(c.LCID))
                .Select(c => new AddableLang { Tag = c.Name, Name = c.DisplayName, Native_ = c.NativeName })
                .GroupBy(a => a.Tag).Select(g => g.First())
                .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        public static void Add(string tag, Action done)
        {
            string script = "$l = Get-WinUserLanguageList; $l.Add('" + tag.Replace("'", "") + "'); Set-WinUserLanguageList $l -Force";
            RunPowerShell(script, () => { Refresh(); RefreshSoon(); done?.Invoke(); });
        }

        public static void Remove(InputLang l, Action done)
        {
            if (Languages.Count <= 1) return;
            if (l.Id == CurrentId) Select(Languages.First(x => x.Id != l.Id));
            // An input method tip looks like "0409:00000409" (language id : layout id).
            string tip = l.LangId.ToString("X4") + ":" + l.Klid;
            string script =
                "$l = Get-WinUserLanguageList; " +
                "foreach ($x in @($l)) { $t = @($x.InputMethodTips | Where-Object { $_ -ieq '" + tip + "' }); " +
                "  foreach ($y in $t) { [void]$x.InputMethodTips.Remove($y) }; " +
                "  if ($t.Count -gt 0 -and $x.InputMethodTips.Count -eq 0) { [void]$l.Remove($x) } }; " +
                "Set-WinUserLanguageList $l -Force";
            RunPowerShell(script, () =>
            {
                // A layout Windows added outside the language list ("substitute" layouts) can still be unloaded.
                Refresh();
                RefreshSoon();
                done?.Invoke();
            });
        }

        static void RunPowerShell(string script, Action done)
        {
            Task.Run(() =>
            {
                try
                {
                    var psi = new ProcessStartInfo("powershell.exe",
                        "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + script.Replace("\"", "\\\"") + "\"")
                    {
                        CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true,
                    };
                    using var p = Process.Start(psi);
                    p.WaitForExit(30000);
                }
                catch { }
                Application.Current?.Dispatcher.BeginInvoke(done);
            });
        }

        public static void OpenKeyboardSettings() => Shell.Open("ms-settings:regionlanguage");
    }

    /// The popup in the lower middle of the screen that shows the language you switched to.
    public static class Hud
    {
        static Window win;
        static TextBlock big, small;
        static DispatcherTimer timer;

        public static void Show(string shortText, string name)
        {
            if (win == null)
            {
                big = new TextBlock { FontSize = 44, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, FontFamily = Theme.UiFont };
                small = new TextBlock { FontSize = 14, FontWeight = FontWeights.Medium, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, FontFamily = Theme.UiFont };
                var stack = new StackPanel();
                stack.Children.Add(big);
                stack.Children.Add(small);
                win = new Window
                {
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                    Topmost = true, ShowInTaskbar = false, ShowActivated = false, ResizeMode = ResizeMode.NoResize,
                    SizeToContent = SizeToContent.WidthAndHeight, Focusable = false, IsHitTestVisible = false,
                    Content = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)), CornerRadius = new CornerRadius(20),
                        Padding = new Thickness(36, 22, 36, 22), Child = stack, MinWidth = 140,
                    },
                };
                win.SourceInitialized += (s, e) => Interop.MakeToolWindow(win, clickThrough: true);
                timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                timer.Tick += (s, e) =>
                {
                    timer.Stop();
                    var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(250));
                    anim.Completed += (s2, e2) => { if (win.Opacity == 0) win.Hide(); };
                    win.BeginAnimation(UIElement.OpacityProperty, anim);
                };
            }
            big.Text = shortText;
            small.Text = name;
            win.BeginAnimation(UIElement.OpacityProperty, null);
            win.Opacity = 1;
            win.Show();
            win.UpdateLayout();
            var area = Interop.WorkAreaAtCursor();
            var (w, h) = Interop.WindowSizePx(win);
            Interop.PlaceWindowPx(win, area.Left + (area.Width - w) / 2, area.Top + (int)(area.Height * 0.8) - h);
            timer.Stop();
            timer.Start();
        }
    }
}
