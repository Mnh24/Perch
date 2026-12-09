// App — entry point, single instance, start-up and shutdown, the tray icon and start at login.

using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using WF = System.Windows.Forms;

namespace Perch
{
    public static class Program
    {
        static Mutex mutex;
        static EventWaitHandle showSignal;
        public static bool LaunchedAtLogin;

        [STAThread]
        public static int Main(string[] args)
        {
            LaunchedAtLogin = args.Any(a => a.Equals("--startup", StringComparison.OrdinalIgnoreCase));
            string id = "Perch-" + Environment.UserName;
            mutex = new Mutex(true, id + "-instance", out bool first);
            if (!first)
            {
                // Already running: ask it to show the dashboard.
                try { EventWaitHandle.OpenExisting(id + "-show").Set(); } catch { }
                return 0;
            }
            showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, id + "-show");

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                Log(e.Exception);
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log(e.ExceptionObject as Exception);
            app.Startup += (s, e) => Start();
            app.Exit += (s, e) => Stop();
            app.Run();
            GC.KeepAlive(mutex);
            return 0;
        }

        static void Log(Exception e)
        {
            if (e == null) return;
            try
            {
                Directory.CreateDirectory(Prefs.Dir);
                File.AppendAllText(Path.Combine(Prefs.Dir, "errors.log"), $"[{DateTime.Now:u}] {e}\n\n");
            }
            catch { }
        }

        static void Start()
        {
            Theme.Load();
            Langs.Refresh();
            KeyTools.Start();
            Hooks.Start();
            ClipHistory.Start();
            Stats.Start();
            Displays.Refresh();
            Displays.ApplyGamma();
            ClaudeUsage.Refresh();
            Tray.Start();

            var poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            poll.Tick += (s, e) => Langs.Poll();
            poll.Start();

            var slow = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            slow.Tick += (s, e) =>
            {
                ClaudeUsage.Refresh();
                // Windows resets gamma ramps now and then (after sleep, colour profile changes, games).
                if (Prefs.Current.NightOn || Prefs.Current.ReduceWhiteDisplays.Count > 0) Displays.ApplyGamma();
            };
            slow.Start();

            SystemEvents.UserPreferenceChanged += (s, e) =>
            {
                if (e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.Color || e.Category == UserPreferenceCategory.VisualStyle)
                    Application.Current.Dispatcher.BeginInvoke(new Action(() => { Theme.Load(); Tools.Refresh(); Tray.Update(); }));
            };
            SystemEvents.DisplaySettingsChanged += (s, e) =>
                Application.Current.Dispatcher.BeginInvoke(new Action(() => { Displays.Refresh(true); Displays.ApplyGamma(); }));
            SystemEvents.SessionSwitch += (s, e) =>
                Application.Current.Dispatcher.BeginInvoke(new Action(() => { Displays.ApplyGamma(); Hooks.Stop(); Hooks.Start(); }));
            SystemEvents.PowerModeChanged += (s, e) =>
            {
                if (e.Mode == PowerModes.Resume)
                    Application.Current.Dispatcher.BeginInvoke(new Action(() => { Displays.ApplyGamma(); Hooks.Stop(); Hooks.Start(); }));
            };

            // A second copy started: show the dashboard.
            var t = new Thread(() =>
            {
                while (true)
                {
                    showSignal.WaitOne();
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() => Dashboard.ShowNear(null)));
                }
            }) { IsBackground = true };
            t.Start();

            var p = Prefs.Current;
            if (!p.LaunchedBefore)
            {
                p.LaunchedBefore = true;
                Prefs.Save();
                Startup.Enabled = true;
                SettingsWindow.ShowWindow();
            }
            else if (!LaunchedAtLogin)
            {
                var d = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                d.Tick += (s, e) => { d.Stop(); Dashboard.ShowNear(null); };
                d.Start();
            }
        }

        static void Stop()
        {
            Hooks.Stop();
            Displays.ResetGamma();
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
            Prefs.SaveNow();
            Extras.SaveNotes();
            Tray.Dispose();
        }

        public static void Quit()
        {
            Application.Current.Shutdown();
        }
    }

    /// Start at login (HKCU Run key).
    public static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool Enabled
        {
            get
            {
                try
                {
                    using var k = Registry.CurrentUser.OpenSubKey(RunKey);
                    return k?.GetValue("Perch") != null;
                }
                catch { return false; }
            }
            set
            {
                try
                {
                    using var k = Registry.CurrentUser.CreateSubKey(RunKey);
                    if (value) k.SetValue("Perch", $"\"{Environment.ProcessPath}\" --startup");
                    else k.DeleteValue("Perch", false);
                }
                catch { }
            }
        }
    }

    /// The tray icon: shows the current language code; left click opens the dashboard, right click a menu.
    public static class Tray
    {
        static WF.NotifyIcon icon;
        static IntPtr lastHandle;
        static string lastText;

        public static void Start()
        {
            icon = new WF.NotifyIcon { Visible = true, Text = "Perch" };
            icon.MouseUp += (s, e) =>
            {
                if (e.Button == WF.MouseButtons.Left) Dashboard.Toggle();
            };
            icon.ContextMenuStrip = new WF.ContextMenuStrip();
            icon.ContextMenuStrip.Opening += (s, e) => BuildMenu(icon.ContextMenuStrip);
            Langs.Changed += Update;
            Update();
        }

        public static void Dispose()
        {
            if (icon != null) { icon.Visible = false; icon.Dispose(); }
        }

        public static void Notify(string title, string text)
        {
            if (icon == null) return;
            icon.BalloonTipTitle = title;
            icon.BalloonTipText = text;
            icon.ShowBalloonTip(5000);
        }

        static bool TaskbarLight()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return (k?.GetValue("SystemUsesLightTheme") as int?) == 1;
            }
            catch { return false; }
        }

        public static void Update()
        {
            if (icon == null) return;
            var cur = Langs.Current;
            string text = cur?.Short ?? "⌨";
            bool enabled = Prefs.Current.Enabled;
            string key = text + enabled + TaskbarLight();
            icon.Text = cur != null ? $"Perch · {cur.Name}" : "Perch";
            if (key == lastText) return;
            lastText = key;
            var old = lastHandle;
            var ic = Render(text, enabled);
            icon.Icon = ic;
            lastHandle = ic.Handle;
            if (old != IntPtr.Zero) Native.DestroyIcon(old);
        }

        /// Draws the language code as the tray icon, sized for the screen's scale.
        static Icon Render(string text, bool enabled)
        {
            int size = Math.Max(16, WF.SystemInformation.SmallIconSize.Width);
            using var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(System.Drawing.Color.Transparent);
                var fg = TaskbarLight() ? System.Drawing.Color.FromArgb(enabled ? 255 : 120, 20, 20, 20)
                                        : System.Drawing.Color.FromArgb(enabled ? 255 : 120, 255, 255, 255);
                float fontSize = size * (text.Length >= 3 ? 0.42f : 0.56f);
                using var font = new Font("Segoe UI", fontSize, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(fg);
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(text, font, brush, new RectangleF(0, 0, size, size + 1), sf);
            }
            return System.Drawing.Icon.FromHandle(bmp.GetHicon());
        }

        static void BuildMenu(WF.ContextMenuStrip m)
        {
            m.Items.Clear();
            Langs.Refresh();
            m.Items.Add("Open Dashboard", null, (s, e) => Dashboard.ShowNear(null));
            m.Items.Add(new WF.ToolStripSeparator());
            foreach (var l in Langs.Languages)
            {
                var lang = l;
                var item = new WF.ToolStripMenuItem($"{l.Short}   {l.Name}") { Checked = l.Id == Langs.CurrentId };
                item.Click += (s, e) => Langs.Select(lang);
                m.Items.Add(item);
            }
            m.Items.Add(new WF.ToolStripSeparator());
            var enabled = new WF.ToolStripMenuItem("Enabled") { Checked = Prefs.Current.Enabled };
            enabled.Click += (s, e) => { Prefs.Current.Enabled = !Prefs.Current.Enabled; Prefs.Save(); Update(); };
            m.Items.Add(enabled);
            var shortcut = new WF.ToolStripMenuItem("Shortcut");
            foreach (var mode in ShortcutModes.All)
            {
                var md = mode;
                var i = new WF.ToolStripMenuItem(mode) { Checked = Prefs.Current.Mode == mode };
                i.Click += (s, e) => { Prefs.Current.Mode = md; Prefs.Save(); };
                shortcut.DropDownItems.Add(i);
            }
            m.Items.Add(shortcut);
            m.Items.Add(new WF.ToolStripSeparator());
            m.Items.Add("Settings…", null, (s, e) => SettingsWindow.ShowWindow());
            m.Items.Add("Quit Perch", null, (s, e) => Program.Quit());
        }
    }
}
