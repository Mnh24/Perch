// Dashboard — the panel that opens from the tray icon: stat tiles, keyboard language, Quick Tools,
// clipboard, timer and clocks, notes, network, Bluetooth, Claude Code usage, displays, audio and processes.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Perch
{
    public class Dashboard : Window
    {
        static Dashboard instance;
        static DateTime hiddenAt = DateTime.MinValue;
        const double PanelWidth = 410, PreferredHeight = 700;

        // Stat tiles
        TextBlock cpuBig, cpuSmall, cpuLoad, memBig, memSmall1, memSmall2, netDown, netUp, netSmall, diskBig, diskSmall1, diskSmall2,
            gpuBig, gpuSmall1, gpuSmall2, gpuSmall3, keyBig, keyName, keySmall, hostText, subText;
        CoreBars cores;
        BarX memBar, diskBar;
        Sparkline cpuSpark, memSpark, netSpark, diskSpark, gpuSpark;
        Switch keySwitch;
        WrapPanel keyChips;
        FlatButton keyPermission;

        // Cards rebuilt on change
        readonly ContentControl toolsBody = new ContentControl(), clipBody = new ContentControl(), clocksBody = new ContentControl(),
            netBody = new ContentControl(), btBody = new ContentControl(), claudeBody = new ContentControl(), displaysBody = new ContentControl(),
            audioBody = new ContentControl(), procsBody = new ContentControl();
        Border btCard;
        FlatButton toolsEdit, clipShortcutButton;
        Switch clipSwitch;
        Segmented procsPicker;
        TextBox notesBox;
        SliderX volumeSlider;
        TextBlock volumeText, volumeIcon;
        string audioSignature = "";
        readonly HashSet<string> pending = new HashSet<string>();
        DispatcherTimer audioTimer;

        public static void Toggle()
        {
            if (instance != null && instance.IsVisible) { instance.HidePanel(); return; }
            // The click on the tray icon already hid the panel (it lost focus): don't reopen it.
            if ((DateTime.UtcNow - hiddenAt).TotalMilliseconds < 350) return;
            ShowNear(null);
        }

        public static void ShowNear(Native.POINT? anchor)
        {
            if (instance == null) instance = new Dashboard();
            instance.Open(anchor);
        }

        public static void HideIfOpen() { if (instance != null && instance.IsVisible) instance.HidePanel(); }

        Dashboard()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = PanelWidth;
            Height = PreferredHeight;
            Title = "Perch";
            BorderThickness = new Thickness(1);
            Build();
            Deactivated += (s, e) => HidePanel();
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) HidePanel(); };
            SourceInitialized += (s, e) => { Theme.StyleWindow(this); Interop.MakeToolWindow(this, noActivate: false); };

            Stats.Changed += () => { if (IsVisible) { UpdateStats(); Schedule("procs", BuildProcs); } };
            Langs.Changed += () => { if (IsVisible) UpdateKeyboard(); };
            Tools.Changed += () => Schedule("tools", BuildTools);
            KeyTools.Changed += () => Schedule("tools", BuildTools);
            ClipHistory.Changed += () => Schedule("clip", BuildClipboard);
            Extras.Changed += () => { Schedule("clocks", BuildClocks); Schedule("net", BuildNetwork); Schedule("bt", BuildBluetooth); };
            ClaudeUsage.Changed += () => Schedule("claude", BuildClaude);
            Displays.Changed += () => Schedule("displays", BuildDisplays);
            Theme.Changed += () => { Build(); if (IsVisible) RefreshAll(); };

            audioTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            audioTimer.Tick += (s, e) => UpdateAudio(false);
        }

        /// Coalesces rebuilds of one card into a single pass after the current event.
        void Schedule(string key, Action build)
        {
            if (!pending.Add(key)) return;
            Dispatcher.BeginInvoke(new Action(() => { pending.Remove(key); build(); }), DispatcherPriority.Background);
        }

        void Open(Native.POINT? anchorPt)
        {
            Native.POINT anchor;
            if (anchorPt.HasValue) anchor = anchorPt.Value; else Native.GetCursorPos(out anchor);
            Langs.Refresh();
            Tools.Refresh();
            Extras.RefreshNetwork();
            Extras.RefreshDevices();
            Displays.Refresh();
            ClaudeUsage.Refresh();
            Stats.Visible = true;
            Stats.SampleNow();
            RefreshAll();

            // Size and place it next to the taskbar corner the pointer is in, kept inside the screen.
            var mi = new Native.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFOEX>() };
            Native.GetMonitorInfo(Native.MonitorFromPoint(anchor, Native.MONITOR_DEFAULTTONEAREST), ref mi);
            var work = mi.rcWork;
            var mon = mi.rcMonitor;
            double scale = Interop.ScaleAt(anchor);
            int margin = (int)(8 * scale);
            int w = (int)(PanelWidth * scale);
            int h = (int)Math.Min(PreferredHeight * scale, work.Height - margin * 2);
            Height = h / scale;
            Show();
            Interop.SetBoundsPx(this, 0, 0, w, h);
            int x = Math.Max(work.Left + margin, Math.Min(anchor.X - w / 2, work.Right - w - margin));
            int y;
            if (work.Top > mon.Top) y = work.Top + margin;                         // taskbar at the top
            else if (work.Bottom < mon.Bottom) y = work.Bottom - h - margin;       // taskbar at the bottom (usual)
            else y = Math.Max(work.Top + margin, Math.Min(anchor.Y - h / 2, work.Bottom - h - margin));
            if (work.Left > mon.Left) x = work.Left + margin;                      // taskbar on the left
            else if (work.Right < mon.Right) x = work.Right - w - margin;          // taskbar on the right
            Interop.PlaceWindowPx(this, x, y);
            Native.ForceForeground(Interop.Handle(this));
            Activate();
            audioTimer.Start();
        }

        void HidePanel()
        {
            if (!IsVisible) return;
            hiddenAt = DateTime.UtcNow;
            Stats.Visible = false;
            audioTimer.Stop();
            Tools.Editing = false;
            Tools.Selected = null;
            Hide();
        }

        /// Closes the dashboard first, for tools that need the whole screen (colour picker, lock, screen off).
        void CloseThen(Action action)
        {
            HidePanel();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            t.Tick += (s, e) => { t.Stop(); action(); };
            t.Start();
        }

        void RefreshAll()
        {
            UpdateStats();
            UpdateKeyboard();
            BuildTools();
            BuildClipboard();
            BuildClocks();
            BuildNetwork();
            BuildBluetooth();
            BuildClaude();
            BuildDisplays();
            UpdateAudio(true);
            BuildProcs();
        }

        // ---------------------------------------------------------------- layout

        void Build()
        {
            Background = Theme.Bg;
            BorderBrush = Theme.Border;

            hostText = Ui.T(Stats.HostName, 14, FontWeights.Bold);
            subText = Ui.Small("");
            var header = Ui.Row(new UIElement[] { Ui.V(2, hostText, subText) },
                new UIElement[]
                {
                    new FlatButton(null, () => SettingsWindow.ShowWindow(), Glyph.Settings, "plain", 13) { ToolTip = "Settings" },
                    new FlatButton(null, Program.Quit, Glyph.Power, "plain", 13) { ToolTip = "Quit Perch" },
                });
            header.Margin = new Thickness(14, 12, 14, 10);

            var grid = new UniformGrid { Columns = 2 };
            grid.Children.Add(Tile(CpuTile()));
            grid.Children.Add(Tile(MemoryTile()));
            grid.Children.Add(Tile(NetworkTile()));
            grid.Children.Add(Tile(DiskTile()));
            grid.Children.Add(Tile(SensorsTile()));
            grid.Children.Add(Tile(KeyboardTile()));
            grid.Margin = new Thickness(-5, -5, -5, 0);

            toolsEdit = new FlatButton("Edit", () =>
            {
                Tools.Editing = !Tools.Editing;
                if (!Tools.Editing) Tools.Selected = null;
                Tools.NotifyChanged();
            }, style: "plain") { ToolTip = "Change tool settings and choose which tools to show" };

            clipSwitch = new Switch(Prefs.Current.ClipboardOn, on => { Prefs.Current.ClipboardOn = on; Prefs.Save(); ClipHistory.SettingsChanged(); }) { ToolTip = "Keep clipboard history" };
            clipShortcutButton = new FlatButton(ClipHistory.ShortcutLabel, () => CloseThen(ClipPopup.Show_), style: "plain") { ToolTip = "Open clipboard history" };

            notesBox = Ui.Field(Extras.Notes, "Jot something down… (saved automatically)", true);
            notesBox.Height = 74;
            notesBox.TextChanged += (s, e) => Extras.Notes = notesBox.Text;

            procsPicker = new Segmented(new[] { "CPU", "Memory" }, Prefs.Current.ProcsByMemory ? 1 : 0,
                i => { Prefs.Current.ProcsByMemory = i == 1; Prefs.Save(); BuildProcs(); }, 10);

            var addClock = new FlatButton(null, null, Glyph.Add, "plain") { ToolTip = "Add a city" };
            addClock.Click += () => Ui.ShowMenu(addClock, Extras.Cities.Select(c => (c.name, Prefs.Current.Clocks.Contains(c.zone), (Action)(() => Extras.AddClock(c.zone)))));

            btCard = Ui.Card("Bluetooth Batteries", Glyph.Bluetooth, null, btBody);
            var stack = Ui.V(10,
                grid,
                Ui.Card("Quick Tools", Glyph.Grid, toolsEdit, toolsBody),
                Ui.Card("Clipboard", Glyph.Clipboard, Ui.H(6, clipShortcutButton, clipSwitch), clipBody),
                Ui.Card("Timer & Clocks", Glyph.Clock, addClock, clocksBody),
                Ui.Card("Notes", Glyph.Note, null, notesBox),
                Ui.Card("Network Details", Glyph.Wifi, null, netBody),
                btCard,
                Ui.Card("Claude Code", Glyph.Sparkle, null, claudeBody),
                Ui.Card("Displays", Glyph.Monitor, null, displaysBody),
                Ui.Card("Audio", Glyph.Volume, null, audioBody),
                Ui.Card("Top processes", Glyph.List, procsPicker, procsBody));
            stack.Margin = new Thickness(12, 0, 12, 12);

            var scroll = new ScrollViewer
            {
                Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly,
            };
            var root = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
            root.Children.Add(scroll);
            Content = root;
        }

        static Border Tile(Border card)
        {
            card.Height = 158;
            card.Margin = new Thickness(5);
            return card;
        }

        static Sparkline Spark()
        {
            var s = new Sparkline { Height = 30, VerticalAlignment = VerticalAlignment.Bottom };
            return s;
        }

        /// A tile: fixed rows on top, sparkline filling the rest.
        static Border TileCard(string title, string glyph, UIElement accessory, Sparkline spark, params UIElement[] rows)
        {
            var card = Ui.Card(title, glyph, accessory, rows);
            if (spark != null)
            {
                var dock = new DockPanel { LastChildFill = true };
                var body = (StackPanel)card.Child;
                card.Child = null;
                DockPanel.SetDock(body, Dock.Top);
                dock.Children.Add(body);
                spark.Margin = new Thickness(0, 4, 0, 0);
                spark.VerticalAlignment = VerticalAlignment.Stretch;
                spark.Height = double.NaN;
                dock.Children.Add(spark);
                card.Child = dock;
            }
            return card;
        }

        Border CpuTile()
        {
            cpuBig = Ui.Big("—"); cpuSmall = Ui.Small(""); cpuLoad = Ui.Small("");
            cores = new CoreBars { Margin = new Thickness(0, 2, 0, 2) };
            cpuSpark = Spark();
            return TileCard("CPU", Glyph.Cpu, null, cpuSpark, cpuBig, cpuSmall, cores, cpuLoad);
        }

        Border MemoryTile()
        {
            memBig = Ui.Big("—"); memSmall1 = Ui.Small(""); memSmall2 = Ui.Small("");
            memBar = new BarX { Margin = new Thickness(0, 2, 0, 2) };
            memSpark = Spark();
            return TileCard("Memory", Glyph.Memory, null, memSpark, memBig, memBar, memSmall1, memSmall2);
        }

        Border NetworkTile()
        {
            netDown = Ui.Big("—"); netUp = Ui.T("", 13, FontWeights.SemiBold); netSmall = Ui.Small("");
            netSpark = Spark();
            return TileCard("Network", Glyph.Network, null, netSpark,
                Ui.H(4, Ui.Icon(Glyph.ArrowDown, 13, Theme.Accent), netDown),
                Ui.H(4, Ui.Icon(Glyph.ArrowUp, 11, Theme.Orange), netUp), netSmall);
        }

        Border DiskTile()
        {
            diskBig = Ui.Big("—"); diskSmall1 = Ui.Small(""); diskSmall2 = Ui.Small("");
            diskBar = new BarX { Margin = new Thickness(0, 2, 0, 2) };
            diskSpark = Spark();
            return TileCard("Disk", Glyph.Disk, null, diskSpark, diskBig, diskBar, diskSmall1, diskSmall2);
        }

        Border SensorsTile()
        {
            gpuBig = Ui.Big("—"); gpuSmall1 = Ui.Small(""); gpuSmall2 = Ui.Small(""); gpuSmall3 = Ui.Small("");
            gpuSpark = Spark();
            return TileCard("GPU & Sensors", Glyph.Thermo, null, gpuSpark, gpuBig, gpuSmall1, gpuSmall2, gpuSmall3);
        }

        Border KeyboardTile()
        {
            keyBig = Ui.Big("—");
            keyName = Ui.Small("");
            keySmall = Ui.Small("");
            keySwitch = new Switch(Prefs.Current.Enabled, on => { Prefs.Current.Enabled = on; Prefs.Save(); Tray.Update(); UpdateKeyboard(); })
            { ToolTip = "Switch language with the shortcut" };
            var add = new FlatButton(null, () => { HidePanel(); LanguagesWindow.ShowWindow(); }, Glyph.Add, "plain") { ToolTip = "Add or remove languages" };
            keyPermission = new FlatButton("Hooks blocked — restart Perch", () => { Hooks.Stop(); Hooks.Start(); UpdateKeyboard(); }, Glyph.Warning, "plain", 10);
            keyPermission.TextBrush = Theme.Orange;
            keyChips = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            var card = Ui.Card("Keyboard", Glyph.Keyboard, Ui.H(4, add, keySwitch),
                Ui.H(6, keyBig, keyName), keySmall, keyPermission, keyChips);
            return card;
        }

        // ---------------------------------------------------------------- updates

        void UpdateStats()
        {
            hostText.Text = Stats.HostName;
            subText.Text = (string.IsNullOrEmpty(Stats.CpuName) ? "" : Stats.CpuName + " · ") + "up " + Stats.Uptime;
            var accent = Theme.AccentColor;

            cpuBig.Text = Ui.Pct(Stats.CpuUser + Stats.CpuSys);
            cpuSmall.Text = $"User {Ui.Pct(Stats.CpuUser)} · Sys {Ui.Pct(Stats.CpuSys)}";
            cores.Set(Stats.Cores);
            cpuLoad.Text = $"{Stats.Processes} processes · {Stats.Threads} threads";
            cpuSpark.Set(1, (Stats.CpuHist.Values, accent, true));

            memBig.Text = $"{Ui.Bytes(Stats.MemUsed)} / {Ui.Bytes(Stats.MemTotal)}";
            var memColor = Stats.MemLoad >= 90 ? Theme.Red : Stats.MemLoad >= 75 ? Theme.Orange : Theme.Accent;
            memBar.Set(Stats.MemTotal > 0 ? Stats.MemUsed / Stats.MemTotal : 0, memColor);
            string pressure = Stats.MemLoad >= 90 ? "High" : Stats.MemLoad >= 75 ? "Elevated" : "Normal";
            memSmall1.Text = $"Pressure {pressure} · Page file {Ui.Pct(Stats.PageFileUse)}";
            memSmall2.Text = $"Committed {Ui.Bytes(Stats.CommitUsed)} · Cached {Ui.Bytes(Stats.Cached)}";
            memSpark.Set(1, (Stats.MemHist.Values, accent, true));

            netDown.Text = Ui.Rate(Stats.NetDown);
            netUp.Text = Ui.Rate(Stats.NetUp);
            netSmall.Text = string.IsNullOrEmpty(Stats.Iface) ? "Offline" : $"{Stats.Iface}  {Stats.Ip}";
            double nmx = Math.Max(Math.Max(Stats.DownHist.Max, Stats.UpHist.Max), 1024);
            netSpark.Set(nmx, (Stats.UpHist.Values, Color.FromRgb(0xFF, 0x9F, 0x0A), false), (Stats.DownHist.Values, accent, true));

            diskBig.Text = $"{Ui.Bytes(Stats.DiskFree)} free";
            diskBar.Set(Stats.DiskTotal > 0 ? 1 - Stats.DiskFree / Stats.DiskTotal : 0);
            diskSmall1.Text = $"{Stats.DiskName} of {Ui.Bytes(Stats.DiskTotal, 2)}";
            diskSmall2.Text = $"R {Ui.Rate(Stats.DiskRead)} · W {Ui.Rate(Stats.DiskWrite)}";
            double dmx = Math.Max(Math.Max(Stats.ReadHist.Max, Stats.WriteHist.Max), 1024);
            diskSpark.Set(dmx, (Stats.WriteHist.Values, Color.FromRgb(0x8E, 0x8E, 0x93), false), (Stats.ReadHist.Values, accent, false));

            gpuBig.Text = $"GPU {Ui.Pct(Stats.Gpu)}";
            string T(double? v) => v.HasValue ? $"{Math.Round(v.Value)}°C" : "—";
            gpuSmall1.Text = $"CPU {T(Stats.CpuTemp)} · GPU {T(Stats.GpuTemp)}";
            gpuSmall2.Text = string.IsNullOrEmpty(Stats.GpuName) ? "Temperatures from Windows sensors" : Stats.GpuName;
            gpuSmall3.Text = Stats.Fans.Count == 0 ? "No fan sensor" : "Fan " + string.Join(" · ", Stats.Fans.Select(f => $"{f:0}%"));
            gpuSpark.Set(1, (Stats.GpuHist.Values, accent, true));
        }

        void UpdateKeyboard()
        {
            var cur = Langs.Current;
            var p = Prefs.Current;
            keyBig.Text = cur?.Short ?? "—";
            keyName.Text = cur?.Name ?? "";
            keySmall.Text = p.Enabled ? $"Tap {p.Mode} to switch" : "Shortcut off";
            keySwitch.IsOn = p.Enabled;
            keyPermission.Visibility = Hooks.Installed ? Visibility.Collapsed : Visibility.Visible;
            keyChips.Children.Clear();
            foreach (var l in Langs.Languages)
            {
                bool on = l.Id == Langs.CurrentId;
                var lang = l;
                var chip = new Border
                {
                    MinWidth = 30, Height = 24, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 5, 5),
                    Padding = new Thickness(6, 0, 6, 0), Cursor = Cursors.Hand, ToolTip = l.Name,
                    Background = on ? Theme.Accent : Theme.Control,
                    Child = new TextBlock
                    {
                        Text = l.Short, FontSize = 11, FontWeight = FontWeights.Bold, FontFamily = Theme.UiFont,
                        Foreground = on ? Theme.OnAccent : Theme.Text, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                    },
                };
                chip.MouseLeftButtonUp += (s, e) => { Langs.Select(lang); UpdateKeyboard(); };
                keyChips.Children.Add(chip);
            }
        }

        // ---------------------------------------------------------------- Quick Tools

        void BuildTools()
        {
            toolsEdit.Text = Tools.Editing ? "Done" : "Edit";
            toolsEdit.TextBrush = Tools.Editing ? Theme.Accent : Theme.Secondary;
            var v = new StackPanel();
            if (Tools.Editing) v.Children.Add(Ui.Small("Tap a tool to change its settings · tap the eye to show or hide it"));
            var grid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 2, 0, 0) };
            foreach (ToolKind k in Enum.GetValues(typeof(ToolKind)))
            {
                if (!Tools.Editing && Tools.IsHidden(k)) continue;
                grid.Children.Add(MakeTile(k));
            }
            v.Children.Add(grid);
            if (Tools.Selected is ToolKind sel) v.Children.Add(ToolSettings(sel));
            if (Tools.SpeedRunning || Tools.SpeedResult != null)
            {
                var t = Ui.Small(Tools.SpeedRunning ? $"Measuring internet speed (about {Prefs.Current.SpeedSeconds} s)…" : "Internet: " + Tools.SpeedResult);
                t.Margin = new Thickness(0, 4, 0, 0);
                v.Children.Add(t);
            }
            toolsBody.Content = v;
        }

        ToolTile MakeTile(ToolKind k)
        {
            bool hidden = Tools.IsHidden(k);
            string title = ToolInfo.Title(k), glyph = ToolInfo.Glyph_(k);
            Color? swatch = null;
            switch (k)
            {
                case ToolKind.KeepAwake: if (Tools.AwakeLeft != null) title = Tools.AwakeLeft; break;
                case ToolKind.Mic: if (Tools.MicMuted) glyph = Glyph.MicOff; break;
                case ToolKind.Color:
                    if (Tools.LastColor != null)
                    {
                        title = Tools.LastColor;
                        try { swatch = (Color)ColorConverter.ConvertFromString(Tools.LastColor); } catch { }
                    }
                    break;
                case ToolKind.Speed: if (Tools.SpeedRunning) title = "Testing…"; break;
                case ToolKind.Timer: if (Extras.TimerRunning) title = Extras.TimerLeft; break;
                case ToolKind.Ocr: if (Extras.OcrBusy) title = "Select…"; break;
            }
            var tile = new ToolTile(glyph, title);
            tile.Update(glyph, title, Tools.IsOn(k), Tools.Selected == k, Tools.Editing, hidden, swatch);
            tile.ToolTip = ToolInfo.Title(k);
            tile.Click += () =>
            {
                if (Tools.Editing) Tools.Edit(k);
                else if (ToolInfo.NeedsFullScreen(k)) CloseThen(() => Tools.Perform(k));
                else Tools.Perform(k);
            };
            tile.EyeClick += () => Tools.SetHidden(k, !hidden);
            tile.ContextMenu = Ui.Menu(new (string, bool, Action)[]
            {
                (ToolInfo.Title(k) + " Settings…", false, () => { Tools.Editing = true; Tools.Selected = k; Tools.NotifyChanged(); }),
                (hidden ? "Show in Quick Tools" : "Hide from Quick Tools", false, () => Tools.SetHidden(k, !hidden)),
            });
            return tile;
        }

        static UIElement Row(string label, params UIElement[] content)
        {
            var l = Ui.T(label, 11);
            l.Width = 78;
            return Ui.H(8, new UIElement[] { l }.Concat(content).ToArray());
        }

        static FlatButton Link(string title, string target) => new FlatButton(title, () => Shell.Open(target), style: "link");

        static FlatButton Picker(string current, IEnumerable<(string label, bool check, Action action)> items)
        {
            var b = new FlatButton(current + "  ▾", null);
            b.Click += () => Ui.ShowMenu(b, items);
            return b;
        }

        UIElement ToolSettings(ToolKind kind)
        {
            var p = Prefs.Current;
            var v = new StackPanel();
            var close = new FlatButton(null, () => { Tools.Selected = null; Tools.NotifyChanged(); }, Glyph.Cancel, "plain");
            v.Children.Add(Ui.Row(new UIElement[] { Ui.Icon(ToolInfo.Glyph_(kind), 12, Theme.Accent), Ui.T(ToolInfo.Title(kind), 12, FontWeights.SemiBold) }, new UIElement[] { close }));
            var about = Ui.Wrap(ToolInfo.About(kind));
            about.Margin = new Thickness(0, 4, 0, 6);
            v.Children.Add(about);
            var opts = new List<UIElement>();
            switch (kind)
            {
                case ToolKind.NightLight:
                    {
                        var pctText = Ui.T(Ui.Pct(p.NightStrength), 11);
                        pctText.Width = 36;
                        var slider = new SliderX(p.NightStrength, 0.05, 1, (val, done) =>
                        {
                            p.NightStrength = val;
                            pctText.Text = Ui.Pct(val);
                            if (p.NightOn) Displays.ApplyGamma();
                            if (done) Prefs.Save();
                        }) { Width = 170 };
                        opts.Add(Row("Warmth", Ui.Icon(Glyph.Sun, 10), slider, pctText));
                        var presets = Ui.H(6,
                            new FlatButton("Light", () => SetWarmth(0.2)), new FlatButton("Medium", () => SetWarmth(0.5)), new FlatButton("Warm", () => SetWarmth(0.8)));
                        opts.Add(Ui.Row(new UIElement[] { presets }, new UIElement[] { Link("Night light settings…", "ms-settings:nightlight") }));
                        opts.Add(Ui.Wrap("Uses the display's colour ramp, so it works on every monitor and stays on until you turn it off."));
                        break;
                    }
                case ToolKind.KeepAwake:
                    opts.Add(Row("Duration", Picker(Tools.DurationText(p.AwakeMinutes),
                        new[] { 0, 15, 30, 60, 120, 240, 480 }.Select(m => (Tools.DurationText(m), m == p.AwakeMinutes,
                            (Action)(() => { p.AwakeMinutes = m; Prefs.Save(); Tools.RestartKeepAwake(); Tools.NotifyChanged(); }))))));
                    opts.Add(Ui.H(8, new Switch(p.AwakeDisplay, on => { p.AwakeDisplay = on; Prefs.Save(); Tools.RestartKeepAwake(); }),
                        Ui.T("Keep the screen on too (otherwise only the PC stays awake)", 11)));
                    break;
                case ToolKind.Color:
                    {
                        string[] ids = { "hex", "rgb", "hsl", "wpf" };
                        opts.Add(Row("Copy as", new Segmented(new[] { "HEX", "RGB", "HSL", "WPF" }, Math.Max(0, Array.IndexOf(ids, p.ColorFormat)),
                            i => { p.ColorFormat = ids[i]; Prefs.Save(); })));
                        break;
                    }
                case ToolKind.Speed:
                    {
                        int[] secs = { 10, 20, 30 };
                        opts.Add(Row("Test length", new Segmented(new[] { "10 s", "20 s", "30 s" }, Math.Max(0, Array.IndexOf(secs, p.SpeedSeconds)),
                            i => { p.SpeedSeconds = secs[i]; Prefs.Save(); })));
                        break;
                    }
                case ToolKind.DarkMode: opts.Add(Link("Colors settings…", "ms-settings:colors")); break;
                case ToolKind.Taskbar: opts.Add(Link("Taskbar settings…", "ms-settings:taskbar")); break;
                case ToolKind.Mic: opts.Add(Link("Sound settings…", "ms-settings:sound")); break;
                case ToolKind.Screensaver:
                    {
                        var b = new FlatButton("Screen saver settings…", () => Shell.Run("control.exe", "desk.cpl,,@screensaver"), style: "link");
                        opts.Add(b);
                        break;
                    }
                case ToolKind.Lock:
                case ToolKind.Sleep: opts.Add(Link("Power & sleep settings…", "ms-settings:powersleep")); break;
                case ToolKind.Snap:
                    {
                        opts.Add(Row("Keys", Picker(SnapKeyOptions.All.First(a => a.id == p.SnapKeys || a.id == "ctrlAlt").label,
                            SnapKeyOptions.All.Select(a => (a.label, a.id == p.SnapKeys, (Action)(() => { p.SnapKeys = a.id; Prefs.Save(); Tools.NotifyChanged(); }))))));
                        string k = SnapKeyOptions.Short(p.SnapKeys);
                        var t = Ui.Wrap($"{k} + ← / →  left or right half\n{k} + ↑  maximize   ·   {k} + ↓  restore\n{k} + Enter  center\n{k} + Shift + ← / →  move to the other monitor\n{k} + Shift + ↑ / ↓  top or bottom half");
                        t.FontFamily = Theme.MonoFont;
                        opts.Add(t);
                        opts.Add(Ui.Wrap("Windows' own Win + arrow keys keep working too."));
                        break;
                    }
                case ToolKind.AppLanguage:
                    if (p.AppLanguages.Count == 0) opts.Add(Ui.Wrap("Switch language in an app and it will be remembered for that app."));
                    else
                    {
                        foreach (var kv in p.AppLanguages.OrderBy(x => x.Key).ToList())
                        {
                            var key = kv.Key;
                            var name = Langs.Languages.FirstOrDefault(l => l.Id == kv.Value)?.Name ?? "—";
                            opts.Add(Ui.Row(new UIElement[] { Ui.T(KeyTools.AppName(key), 11) },
                                new UIElement[] { Ui.Small(name), new FlatButton(null, () => { p.AppLanguages.Remove(key); Prefs.Save(); Tools.NotifyChanged(); }, Glyph.Cancel, "plain") }));
                        }
                        opts.Add(new FlatButton("Forget all", KeyTools.ForgetAppLanguages));
                    }
                    break;
                case ToolKind.FixLayout:
                    opts.Add(Ui.Wrap("Shortcut: Win + Alt + T. Example: \"sghfh\" typed on the English layout becomes Kurdish, and the keyboard switches to Kurdish."));
                    break;
                case ToolKind.Snippets:
                    opts.Add(Ui.Row(new UIElement[] { Ui.T($"{p.Snippets.Count} snippet{(p.Snippets.Count == 1 ? "" : "s")}", 11) },
                        new UIElement[] { new FlatButton("Edit snippets…", () => { HidePanel(); SnippetsWindow.ShowWindow(); }) }));
                    break;
                case ToolKind.MouseScroll:
                    opts.Add(Ui.Wrap("Turn this on if your mouse wheel scrolls the \"wrong\" way. Only whole wheel notches change; precision touchpads keep their own setting (Settings › Bluetooth & devices › Touchpad)."));
                    break;
                case ToolKind.Ocr:
                    opts.Add(Ui.Wrap("Uses Windows' built-in text recognition for the languages you have installed."));
                    break;
                case ToolKind.Timer:
                    opts.Add(Row("Minutes", Picker(p.TimerMinutes.ToString(),
                        new[] { 1, 5, 10, 15, 25, 30, 45, 60, 90 }.Select(m => (m.ToString(), m == p.TimerMinutes, (Action)(() => { p.TimerMinutes = m; Prefs.Save(); Tools.NotifyChanged(); }))))));
                    break;
                case ToolKind.Downloads:
                    opts.Add(Row("Older than", Picker($"{p.DownloadsDays} days",
                        new[] { 7, 14, 30, 60, 90, 180 }.Select(d => ($"{d} days", d == p.DownloadsDays, (Action)(() => { p.DownloadsDays = d; Prefs.Save(); Tools.NotifyChanged(); }))))));
                    break;
            }
            foreach (var o in opts) { if (o is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 0, 6); v.Children.Add(o); }
            v.Children.Add(Ui.H(8, new Switch(!Tools.IsHidden(kind), on => Tools.SetHidden(kind, !on)), Ui.T("Show in Quick Tools", 11)));
            return new Border { Background = Theme.CardHover, CornerRadius = new CornerRadius(9), Padding = new Thickness(10), Margin = new Thickness(0, 6, 0, 0), Child = v };
        }

        static void SetWarmth(double v)
        {
            Prefs.Current.NightStrength = v;
            Prefs.Current.NightOn = true;
            Prefs.Save();
            Displays.ApplyGamma();
            Tools.NotifyChanged();
        }

        // ---------------------------------------------------------------- Clipboard

        void BuildClipboard()
        {
            var p = Prefs.Current;
            clipSwitch.IsOn = p.ClipboardOn;
            clipShortcutButton.Text = ClipHistory.ShortcutLabel;
            clipShortcutButton.Visibility = p.ClipboardOn && p.ClipShortcut != "off" ? Visibility.Visible : Visibility.Collapsed;
            var v = new StackPanel();
            if (!p.ClipboardOn) v.Children.Add(Ui.Small("History is off"));
            else if (ClipHistory.Items.Count == 0) v.Children.Add(Ui.Wrap($"Copied text and screenshots appear here. Press {ClipHistory.ShortcutLabel} anywhere to paste from history."));
            else
            {
                foreach (var c in ClipHistory.Items.OrderByDescending(i => i.Pinned).ThenByDescending(i => i.Date).Take(5))
                {
                    var item = c;
                    var h = new DockPanel();
                    var when = Ui.T(Ui.Relative(c.Date), 10, null, Theme.Tertiary);
                    DockPanel.SetDock(when, Dock.Right);
                    h.Children.Add(when);
                    var left = new StackPanel { Orientation = Orientation.Horizontal };
                    if (c.Pinned) left.Children.Add(new TextBlock { Text = Glyph.Pin, FontFamily = Theme.IconFont, FontSize = 9, Foreground = Theme.Secondary, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
                    if (c.IsImage)
                    {
                        var img = ClipHistory.LoadImage(c.ImageFile, 40);
                        if (img != null) left.Children.Add(new Border { CornerRadius = new CornerRadius(3), ClipToBounds = true, Margin = new Thickness(0, 0, 6, 0), Child = new Image { Source = img, Width = 28, Height = 16, Stretch = Stretch.UniformToFill } });
                    }
                    var text = Ui.T(c.IsImage ? c.Label : c.Text.Replace("\r", " ").Replace("\n", " ").Trim(), 12);
                    text.MaxWidth = 290;
                    left.Children.Add(text);
                    h.Children.Add(left);
                    var row = new Border
                    {
                        Child = h, Background = Theme.CardHover, CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 3, 6, 3),
                        Margin = new Thickness(0, 0, 0, 2), Cursor = Cursors.Hand,
                        ToolTip = c.IsImage ? c.Label : (c.Text.Length > 400 ? c.Text.Substring(0, 400) + "…" : c.Text),
                    };
                    row.MouseLeftButtonUp += (s, e) => { ClipHistory.Copy(item); Hud.Show("📋", "Copied"); };
                    v.Children.Add(row);
                }
                var footer = Ui.Row(new UIElement[] { Ui.Small($"{ClipHistory.Items.Count} saved · press {ClipHistory.ShortcutLabel} to open all") },
                    new UIElement[] { new FlatButton("Clear", ClipHistory.Clear, style: "plain") });
                footer.Margin = new Thickness(0, 2, 0, 0);
                v.Children.Add(footer);
            }
            clipBody.Content = v;
        }

        // ---------------------------------------------------------------- Timer & clocks

        void BuildClocks()
        {
            var v = new StackPanel();
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Ui.Icon(Glyph.Timer, 14, Extras.TimerRunning ? Theme.Accent : Theme.Secondary));
            if (Extras.TimerRunning)
            {
                var t = Ui.T(Extras.TimerLeft, 17, FontWeights.Bold);
                t.Margin = new Thickness(8, 0, 0, 0);
                var d = new DockPanel();
                var stop = new FlatButton("Stop", Extras.ToggleTimer);
                DockPanel.SetDock(stop, Dock.Right);
                d.Children.Add(stop);
                row.Children.Add(t);
                d.Children.Add(row);
                v.Children.Add(d);
            }
            else
            {
                foreach (var m in new[] { 5, 15, 25, 45 })
                {
                    int mm = m;
                    var b = new FlatButton($"{m}m", () => { Prefs.Current.TimerMinutes = mm; Prefs.Save(); Extras.ToggleTimer(); }) { Margin = new Thickness(8, 0, 0, 0) };
                    row.Children.Add(b);
                }
                v.Children.Add(row);
            }
            if (Prefs.Current.Clocks.Count > 0)
            {
                var grid = new UniformGrid { Columns = 3, Margin = new Thickness(-3, 6, -3, 0) };
                foreach (var zone in Prefs.Current.Clocks)
                {
                    var z = zone;
                    var time = Ui.T(Extras.TimeIn(zone), 14, FontWeights.SemiBold);
                    time.HorizontalAlignment = HorizontalAlignment.Center;
                    var city = Ui.T(Extras.CityName(zone), 10, null, Theme.Secondary);
                    city.HorizontalAlignment = HorizontalAlignment.Center;
                    var cell = new Border
                    {
                        Background = Theme.CardHover, CornerRadius = new CornerRadius(7), Padding = new Thickness(0, 4, 0, 4), Margin = new Thickness(3),
                        Child = Ui.V(1, time, city),
                        ContextMenu = Ui.Menu(new (string, bool, Action)[] { ($"Remove {Extras.CityName(zone)}", false, () => Extras.RemoveClock(z)) }),
                        ToolTip = "Right-click to remove",
                    };
                    grid.Children.Add(cell);
                }
                v.Children.Add(grid);
            }
            clocksBody.Content = v;
        }

        // ---------------------------------------------------------------- Network details

        void BuildNetwork()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int r = 0;
            void AddRow(string label, UIElement value)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var l = Ui.Small(label);
                l.Margin = new Thickness(0, 2, 0, 2);
                Grid.SetRow(l, r); Grid.SetColumn(l, 0);
                Grid.SetRow(value, r); Grid.SetColumn(value, 1);
                g.Children.Add(l); g.Children.Add(value);
                r++;
            }
            UIElement Value(string s)
            {
                var t = new TextBox
                {
                    Text = string.IsNullOrEmpty(s) ? "—" : s, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                    Foreground = Theme.Text, FontSize = 12, FontFamily = Theme.UiFont, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center,
                };
                return t;
            }
            AddRow("Local IP", Value(Stats.Ip));
            AddRow("Router", Value(Extras.Router));
            AddRow("DNS", Value(string.Join(", ", Extras.Dns.Take(2))));
            AddRow("Public IP", Extras.PublicIP != null ? Value(Extras.PublicIP)
                : new FlatButton("Show", Extras.FetchPublicIP) { ToolTip = "Asks api.ipify.org which address the internet sees" });
            var ping = new StackPanel { Orientation = Orientation.Horizontal };
            if (Extras.Pinging) ping.Children.Add(Ui.Small("Pinging 1.1.1.1…  "));
            if (Extras.Ping != null) { var pt = Ui.T(Extras.Ping, 12); pt.Margin = new Thickness(0, 0, 8, 0); ping.Children.Add(pt); }
            var pb = new FlatButton(Extras.Ping == null ? "Test" : "Again", Extras.RunPing) { Enabled = !Extras.Pinging };
            ping.Children.Add(pb);
            AddRow("Ping", ping);
            netBody.Content = g;
        }

        // ---------------------------------------------------------------- Bluetooth

        void BuildBluetooth()
        {
            btCard.Visibility = Extras.Devices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            var v = new StackPanel();
            foreach (var d in Extras.Devices)
            {
                var level = Ui.T($"{d.Level}%", 12);
                level.Foreground = d.Level <= 20 ? Theme.Red : Theme.Text;
                v.Children.Add(Ui.Row(new UIElement[] { Ui.Icon(Glyph.Battery, 12), Ui.T(d.Name, 12) }, new UIElement[] { level }));
            }
            btBody.Content = v;
        }

        // ---------------------------------------------------------------- Claude Code

        void BuildClaude()
        {
            var s = ClaudeUsage.Summary;
            if (!s.Available) { claudeBody.Content = Ui.Small("No Claude Code usage found on this PC"); return; }
            var left = Ui.V(3,
                Ui.Small("Today"),
                Ui.Big($"{Ui.Tokens(s.Today.Total)} tokens"),
                Ui.Small($"In {Ui.Tokens(s.Today.Input + s.Today.CacheWrite)} · Out {Ui.Tokens(s.Today.Output)} · Cache {Ui.Tokens(s.Today.CacheRead)}"),
                Ui.Small(string.Join(" · ", s.Models.Take(2).Select(m => $"{m.name} {Ui.Pct(m.share)}"))));
            double mx = Math.Max(s.Days.Max(), 1);
            var bars = new StackPanel { Orientation = Orientation.Horizontal, Height = 44, HorizontalAlignment = HorizontalAlignment.Right };
            for (int i = 0; i < 7; i++)
            {
                bars.Children.Add(new Border
                {
                    Width = 13, Height = Math.Max(2, 44 * s.Days[i] / mx), VerticalAlignment = VerticalAlignment.Bottom,
                    CornerRadius = new CornerRadius(2), Margin = new Thickness(2, 0, 2, 0),
                    Background = Theme.WithAlpha(Theme.AccentColor, i == 6 ? 1 : 0.5), ToolTip = Ui.Tokens(s.Days[i]),
                });
            }
            var weekText = Ui.Small($"7 days · {Ui.Tokens(s.WeekTotal)}");
            weekText.HorizontalAlignment = HorizontalAlignment.Right;
            var right = Ui.V(4, bars, weekText);
            right.VerticalAlignment = VerticalAlignment.Bottom;
            var d = new DockPanel();
            DockPanel.SetDock(right, Dock.Right);
            d.Children.Add(right);
            d.Children.Add(left);
            claudeBody.Content = d;
        }

        // ---------------------------------------------------------------- Displays

        void BuildDisplays()
        {
            var v = new StackPanel();
            if (Displays.List.Count == 0) v.Children.Add(Ui.Small("No displays"));
            var p = Prefs.Current;
            for (int i = 0; i < Displays.List.Count; i++)
            {
                var d = Displays.List[i];
                if (i > 0) v.Children.Add(Ui.Separator());
                var right = new List<UIElement>();
                if (d.CanInput)
                {
                    var inputs = MonitorInputs.All.Select(a => (a.name, a.value == d.Input, (Action)(() => Displays.SetInput(d, a.value))));
                    var b = new FlatButton(MonitorInputs.Name(d.Input) + " ▾", null, style: "plain") { ToolTip = "Switch this monitor's input" };
                    b.Click += () => Ui.ShowMenu(b, inputs);
                    right.Add(b);
                }
                if (d.Modes.Count > 1)
                {
                    var cur = d.Modes.FirstOrDefault(m => m.Id == d.CurrentMode);
                    var b = new FlatButton((cur?.Label ?? "Resolution") + " ▾", null, style: "plain") { ToolTip = "Resolution" };
                    b.Click += () => Ui.ShowMenu(b, d.Modes.Select(m => (m.Label, m.Id == d.CurrentMode, (Action)(() => Displays.SetMode(d, m)))));
                    right.Add(b);
                }
                var name = Ui.T(d.Name, 12, FontWeights.SemiBold);
                name.MaxWidth = 170;
                v.Children.Add(Ui.Row(new UIElement[] { Ui.Icon(d.Builtin ? Glyph.Laptop : Glyph.Monitor, 12), name }, right.ToArray()));

                UIElement brightness;
                if (d.CanBrightness)
                {
                    var pct = Ui.T(Ui.Pct(d.Brightness), 11, null, Theme.Secondary);
                    pct.Width = 34;
                    pct.TextAlignment = TextAlignment.Right;
                    var dd = d;
                    var slider = new SliderX(d.Brightness, 0, 1, (val, done) => { pct.Text = Ui.Pct(val); Displays.SetBrightness(dd, val); });
                    var g = new DockPanel();
                    var ic = Ui.Icon(Glyph.Sun, 11);
                    DockPanel.SetDock(ic, Dock.Left);
                    DockPanel.SetDock(pct, Dock.Right);
                    g.Children.Add(ic); g.Children.Add(pct); g.Children.Add(slider);
                    slider.Margin = new Thickness(6, 0, 6, 0);
                    brightness = g;
                }
                else
                {
                    brightness = Ui.H(8, Ui.Icon(Glyph.Sun, 11), Ui.Small(d.BrightnessKnown ? "Brightness control not supported" : "Connecting…"));
                }
                ((FrameworkElement)brightness).Margin = new Thickness(0, 6, 0, 0);
                v.Children.Add(brightness);

                var disp = d;
                var reduce = Ui.Row(new UIElement[] { Ui.Icon(Glyph.Contrast, 11), Ui.T("Reduce White Point", 12) },
                    new UIElement[] { new Switch(Displays.ReduceWhite(d), on => Displays.SetReduceWhite(disp, on)) });
                reduce.Margin = new Thickness(0, 6, 0, 0);
                v.Children.Add(reduce);
                if (Displays.ReduceWhite(d))
                {
                    var pct = Ui.T($"{Math.Round(p.WhitePointStrength * 100)}%", 11, null, Theme.Secondary);
                    pct.Width = 34;
                    var slider = new SliderX(p.WhitePointStrength, 0.1, 0.6, (val, done) =>
                    {
                        p.WhitePointStrength = val;
                        pct.Text = $"{Math.Round(val * 100)}%";
                        Displays.ApplyGamma();
                        if (done) Prefs.Save();
                    }) { Width = 200 };
                    var r = Ui.H(8, Ui.Small("Strength"), slider, pct);
                    r.Margin = new Thickness(19, 4, 0, 0);
                    v.Children.Add(r);
                }
            }
            displaysBody.Content = v;
        }

        // ---------------------------------------------------------------- Audio

        void UpdateAudio(bool force)
        {
            var outputs = Audio.Outputs();
            string current = Audio.DefaultOutputId();
            var playing = Audio.Playing();
            var (volume, muted, ok) = Audio.OutputVolume();
            string sig = string.Join("|", outputs.Select(o => o.Id)) + "#" + current + "#" + string.Join("|", playing.Select(a => a.Name)) + "#" + ok;
            if (force || sig != audioSignature)
            {
                audioSignature = sig;
                BuildAudio(outputs, current, playing, ok);
            }
            if (volumeSlider != null) volumeSlider.Value = volume;
            if (volumeText != null) volumeText.Text = Ui.Pct(volume);
            if (volumeIcon != null) volumeIcon.Text = muted || volume == 0 ? Glyph.Mute : Glyph.Volume;
        }

        void BuildAudio(List<AudioDevice> outputs, string current, List<PlayingApp> playing, bool ok)
        {
            var v = new StackPanel();
            var curName = outputs.FirstOrDefault(o => o.Id == current)?.Name ?? "Output";
            var device = new FlatButton(curName + " ▾", null, style: "plain");
            device.Click += () => Ui.ShowMenu(device, outputs.Select(o => (o.Name, o.Id == current, (Action)(() => { Audio.SetDefaultOutput(o.Id); UpdateAudio(true); }))));
            v.Children.Add(device);
            volumeIcon = Ui.Icon(Glyph.Volume, 11);
            if (ok)
            {
                volumeText = Ui.T("", 11, null, Theme.Secondary);
                volumeText.Width = 34;
                volumeText.TextAlignment = TextAlignment.Right;
                volumeSlider = new SliderX(0, 0, 1, (val, done) => { Audio.SetOutputVolume(val); volumeText.Text = Ui.Pct(val); });
                var d = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
                var label = Ui.T("Volume", 12);
                label.Width = 56;
                DockPanel.SetDock(label, Dock.Left);
                DockPanel.SetDock(volumeIcon, Dock.Left);
                DockPanel.SetDock(volumeText, Dock.Right);
                volumeIcon.Margin = new Thickness(0, 0, 6, 0);
                d.Children.Add(label); d.Children.Add(volumeIcon); d.Children.Add(volumeText); d.Children.Add(volumeSlider);
                v.Children.Add(d);
            }
            else
            {
                volumeSlider = null; volumeText = null;
                v.Children.Add(Ui.Small("Volume set on the device"));
            }
            if (playing.Count == 0)
            {
                var t = Ui.Small("No apps are playing sound");
                t.HorizontalAlignment = HorizontalAlignment.Center;
                t.Margin = new Thickness(0, 6, 0, 0);
                v.Children.Add(t);
            }
            else
            {
                var w = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
                w.Children.Add(new TextBlock { Text = "Playing: ", FontSize = 11, Foreground = Theme.Secondary, FontFamily = Theme.UiFont, VerticalAlignment = VerticalAlignment.Center });
                foreach (var a in playing)
                {
                    var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 0) };
                    var icon = Stats.IconFor(a.Path);
                    if (icon != null) item.Children.Add(new Image { Source = icon, Width = 14, Height = 14, Margin = new Thickness(0, 0, 3, 0) });
                    item.Children.Add(Ui.T(a.Name, 11));
                    w.Children.Add(item);
                }
                v.Children.Add(w);
            }
            audioBody.Content = v;
        }

        // ---------------------------------------------------------------- Processes

        void BuildProcs()
        {
            bool byMem = Prefs.Current.ProcsByMemory;
            procsPicker.Selected = byMem ? 1 : 0;
            var v = new StackPanel();
            foreach (var p in Stats.TopProcs(byMem))
            {
                var proc = p;
                var d = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var icon = Stats.IconFor(p.Path);
                UIElement ic = icon != null ? new Image { Source = icon, Width = 16, Height = 16 } : (UIElement)Ui.Icon(Glyph.Settings, 12);
                ((FrameworkElement)ic).Margin = new Thickness(0, 0, 8, 0);
                ((FrameworkElement)ic).Width = 16;
                DockPanel.SetDock(ic, Dock.Left);
                d.Children.Add(ic);
                bool self = p.Pids.Contains(Environment.ProcessId);
                UIElement quit = self ? (UIElement)new Border { Width = 18 } :
                    new FlatButton(null, () =>
                    {
                        var r = MessageBox.Show($"Quit {proc.Name}{(proc.Count > 1 ? $" ({proc.Count} processes)" : "")}? Unsaved work in it may be lost.",
                            "Perch", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
                        if (r == MessageBoxResult.OK) Stats.Quit(proc);
                    }, Glyph.Cancel, "plain") { ToolTip = $"Quit {p.Name}" };
                DockPanel.SetDock(quit, Dock.Right);
                d.Children.Add(quit);
                var val = Ui.T(byMem ? Ui.Bytes(p.Mem) : $"{p.Cpu:0.0}%", 12, null, Theme.Secondary);
                val.Margin = new Thickness(8, 0, 6, 0);
                DockPanel.SetDock(val, Dock.Right);
                d.Children.Add(val);
                d.Children.Add(Ui.T(p.Name + (p.Count > 1 ? $" ({p.Count})" : ""), 12));
                v.Children.Add(d);
            }
            if (v.Children.Count == 0) v.Children.Add(Ui.Small("Reading processes…"));
            procsBody.Content = v;
        }
    }
}
