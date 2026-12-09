// Clip — clipboard history: listens for copies, keeps text, images and screenshots, and the popup
// (opened with the clipboard shortcut) that types the picked item into the app you're using.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Perch
{
    public class ClipItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string Text { get; set; } = "";
        public string ImageFile { get; set; }
        public string Label { get; set; }
        public string Hash { get; set; }
        public string App { get; set; }
        public DateTime Date { get; set; } = DateTime.Now;
        public bool Pinned { get; set; }
        public bool IsImage => ImageFile != null;
    }

    public static class ClipHistory
    {
        public static List<ClipItem> Items = new List<ClipItem>();
        public static event Action Changed;

        static readonly string StoreFile = Path.Combine(Prefs.Dir, "clipboard.json");
        public static readonly string ImageDir = Path.Combine(Prefs.Dir, "ClipImages");
        static HwndSource listener;
        static DateTime suppressUntil = DateTime.MinValue;
        static DispatcherTimer readTimer;
        static FileSystemWatcher shotWatcher;

        public static readonly (string id, string label)[] Shortcuts =
        {
            ("altV", "Alt + V"), ("ctrlShiftV", "Ctrl + Shift + V"), ("ctrlAltV", "Ctrl + Alt + V"),
            ("winV", "Win + V (replaces Windows')"), ("off", "Off"),
        };

        public static string ShortcutLabel => Shortcuts.FirstOrDefault(s => s.id == Prefs.Current.ClipShortcut).label?.Replace(" (replaces Windows')", "") ?? "Alt + V";

        [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
        public static uint Sequence() => GetClipboardSequenceNumber();

        public static void Suppress(double seconds) => suppressUntil = DateTime.UtcNow.AddSeconds(seconds);

        public static bool HotKeyMatches(int vk, HashSet<string> mods)
        {
            var p = Prefs.Current;
            if (vk != 0x56 || !p.ClipboardOn) return false;
            switch (p.ClipShortcut)
            {
                case "altV": return mods.SetEquals(new[] { "alt" }) && !Hooks.IsDown(Hooks.VK_RMENU);
                case "ctrlShiftV": return mods.SetEquals(new[] { "ctrl", "shift" });
                case "ctrlAltV": return mods.SetEquals(new[] { "ctrl", "alt" });
                case "winV": return mods.SetEquals(new[] { "win" });
                default: return false;
            }
        }

        // ---------- storage ----------

        public static void Start()
        {
            Load();
            var prm = new HwndSourceParameters("PerchClipboard") { ParentWindow = new IntPtr(-3), Width = 0, Height = 0, WindowStyle = 0 };
            listener = new HwndSource(prm);
            listener.AddHook(WndProc);
            Native.AddClipboardFormatListener(listener.Handle);
            readTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            readTimer.Tick += (s, e) => { readTimer.Stop(); Read(); };
            UpdateScreenshotWatcher();
        }

        static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_CLIPBOARDUPDATE)
            {
                readTimer.Stop();
                readTimer.Start();
            }
            return IntPtr.Zero;
        }

        static void Load()
        {
            try
            {
                if (Prefs.Current.ClipRemember && File.Exists(StoreFile))
                    Items = JsonSerializer.Deserialize<List<ClipItem>>(File.ReadAllText(StoreFile)) ?? new List<ClipItem>();
            }
            catch { Items = new List<ClipItem>(); }
            Items = Items.Where(i => !i.IsImage || File.Exists(Path.Combine(ImageDir, i.ImageFile))).ToList();
        }

        static void Save()
        {
            try
            {
                Directory.CreateDirectory(Prefs.Dir);
                if (Prefs.Current.ClipRemember) File.WriteAllText(StoreFile, JsonSerializer.Serialize(Items));
                else if (File.Exists(StoreFile)) File.Delete(StoreFile);
            }
            catch { }
            PruneImages();
        }

        static void PruneImages()
        {
            try
            {
                if (!Directory.Exists(ImageDir)) return;
                var keep = new HashSet<string>(Items.Where(i => i.IsImage).Select(i => i.ImageFile), StringComparer.OrdinalIgnoreCase);
                foreach (var f in Directory.GetFiles(ImageDir))
                    if (!keep.Contains(Path.GetFileName(f))) File.Delete(f);
            }
            catch { }
        }

        public static void SettingsChanged()
        {
            Trim();
            Save();
            UpdateScreenshotWatcher();
            Changed?.Invoke();
        }

        static void Trim()
        {
            int limit = Prefs.Current.ClipLimit;
            while (Items.Count > limit)
            {
                int idx = Items.FindLastIndex(i => !i.Pinned);
                if (idx < 0) break;
                Items.RemoveAt(idx);
            }
        }

        static void Insert(ClipItem item)
        {
            Items.Insert(0, item);
            Trim();
            Save();
            Changed?.Invoke();
        }

        // ---------- reading the clipboard ----------

        static bool Excluded()
        {
            if (Native.IsClipboardFormatAvailable(Native.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"))) return true;
            if (Native.IsClipboardFormatAvailable(Native.RegisterClipboardFormat("Clipboard Viewer Ignore"))) return true;
            const string can = "CanIncludeInClipboardHistory";
            if (Native.IsClipboardFormatAvailable(Native.RegisterClipboardFormat(can)))
            {
                try
                {
                    if (Clipboard.GetData(can) is MemoryStream ms)
                    {
                        var b = ms.ToArray();
                        if (b.Length >= 4 && BitConverter.ToInt32(b, 0) == 0) return true;
                    }
                }
                catch { return true; }
            }
            return false;
        }

        static string OwnerApp()
        {
            try
            {
                IntPtr owner = Native.GetClipboardOwner();
                if (owner == IntPtr.Zero) return null;
                uint pid = Native.WindowPid(owner);
                if (pid == (uint)Environment.ProcessId) return null;
                string path = Native.ProcessPath(pid);
                if (path == null) return null;
                var d = FileVersionInfo.GetVersionInfo(path).FileDescription;
                return string.IsNullOrWhiteSpace(d) ? Path.GetFileNameWithoutExtension(path) : d.Trim();
            }
            catch { return null; }
        }

        static void Read()
        {
            if (!Prefs.Current.ClipboardOn || DateTime.UtcNow < suppressUntil) return;
            try
            {
                if (Excluded()) return;
                if (Clipboard.ContainsText())
                {
                    string text = Clipboard.GetText();
                    if (string.IsNullOrWhiteSpace(text)) return;
                    var existing = Items.FirstOrDefault(i => !i.IsImage && i.Text == text);
                    if (existing != null)
                    {
                        Items.Remove(existing);
                        existing.Date = DateTime.Now;
                        Items.Insert(0, existing);
                        Save();
                        Changed?.Invoke();
                        return;
                    }
                    Insert(new ClipItem { Text = text, App = OwnerApp() });
                }
                else if (Clipboard.ContainsImage())
                {
                    var img = Clipboard.GetImage();
                    if (img != null) AddImage(img, OwnerApp());
                }
            }
            catch (Exception e) { Debug.WriteLine(e); }
        }

        public static void AddImage(BitmapSource img, string app)
        {
            byte[] png;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(img));
            using (var ms = new MemoryStream()) { enc.Save(ms); png = ms.ToArray(); }
            AddImageBytes(png, img.PixelWidth, img.PixelHeight, app);
        }

        static void AddImageBytes(byte[] png, int w, int h, string app)
        {
            string hash = Convert.ToHexString(SHA256.HashData(png)).Substring(0, 24);
            var existing = Items.FirstOrDefault(i => i.Hash == hash);
            if (existing != null)
            {
                Items.Remove(existing);
                existing.Date = DateTime.Now;
                Items.Insert(0, existing);
                Save();
                Changed?.Invoke();
                return;
            }
            Directory.CreateDirectory(ImageDir);
            string file = hash + ".png";
            File.WriteAllBytes(Path.Combine(ImageDir, file), png);
            Insert(new ClipItem { ImageFile = file, Hash = hash, Label = $"Image {w}×{h}", App = app });
        }

        static void UpdateScreenshotWatcher()
        {
            shotWatcher?.Dispose();
            shotWatcher = null;
            if (!Prefs.Current.ClipboardOn || !Prefs.Current.ClipScreenshots) return;
            string dir = Native.KnownFolder(Native.FOLDERID_Screenshots)
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
            if (!Directory.Exists(dir)) return;
            shotWatcher = new FileSystemWatcher(dir, "*.png") { EnableRaisingEvents = true };
            shotWatcher.Created += (s, e) =>
            {
                System.Threading.Thread.Sleep(600);   // let Windows finish writing the file
                try
                {
                    byte[] png = File.ReadAllBytes(e.FullPath);
                    var frame = BitmapFrame.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    int w = frame.PixelWidth, h = frame.PixelHeight;
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() => AddImageBytes(png, w, h, "Screenshot")));
                }
                catch { }
            };
        }

        // ---------- actions ----------

        public static void WriteToClipboard(ClipItem item)
        {
            Suppress(1.0);
            try
            {
                if (item.IsImage)
                {
                    var bmp = LoadImage(item.ImageFile, 0);
                    if (bmp != null) Clipboard.SetImage(bmp);
                }
                else Clipboard.SetText(item.Text);
            }
            catch { }
        }

        /// Copies an item and moves it to the top.
        public static void Copy(ClipItem item)
        {
            WriteToClipboard(item);
            Items.Remove(item);
            item.Date = DateTime.Now;
            Items.Insert(0, item);
            Save();
            Changed?.Invoke();
        }

        public static void TogglePin(ClipItem item) { item.Pinned = !item.Pinned; Save(); Changed?.Invoke(); }
        public static void Remove(ClipItem item) { Items.Remove(item); Save(); Changed?.Invoke(); }
        public static void Clear() { Items = Items.Where(i => i.Pinned).ToList(); Save(); Changed?.Invoke(); }

        static readonly Dictionary<string, BitmapSource> thumbs = new Dictionary<string, BitmapSource>();

        public static BitmapSource LoadImage(string file, int decodeHeight)
        {
            string key = file + "|" + decodeHeight;
            if (thumbs.TryGetValue(key, out var cached)) return cached;
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.UriSource = new Uri(Path.Combine(ImageDir, file));
                if (decodeHeight > 0) bi.DecodePixelHeight = decodeHeight;
                bi.EndInit();
                bi.Freeze();
                if (decodeHeight > 0) thumbs[key] = bi;
                return bi;
            }
            catch { return null; }
        }
    }

    /// The clipboard history popup.
    public class ClipPopup : Window
    {
        static ClipPopup instance;
        IntPtr previousWindow;
        readonly TextBox search;
        readonly StackPanel list;
        readonly ScrollViewer scroll;
        int selected;
        bool closing;
        List<ClipItem> visible = new List<ClipItem>();
        readonly List<Border> rows = new List<Border>();

        public static void Toggle()
        {
            if (instance != null && instance.IsVisible && !instance.closing) { instance.Close(); return; }
            Show_();
        }

        public static void Show_()
        {
            if (instance != null && !instance.closing) instance.Close();
            instance = new ClipPopup();
            instance.Open();
        }

        ClipPopup()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = 430;
            Height = 490;
            Background = Theme.Bg;
            BorderBrush = Theme.Border;
            BorderThickness = new Thickness(1);
            Title = "Clipboard History";

            search = Ui.Field("", "Search");
            search.TextChanged += (s, e) => { selected = 0; Rebuild(); };
            list = new StackPanel();
            scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };

            var clear = new FlatButton("Clear all", () => { ClipHistory.Clear(); Rebuild(); }, style: "plain") { ToolTip = "Removes everything except pinned items" };
            var header = Ui.Row(new UIElement[] { Ui.Icon(Glyph.Clipboard, 14, Theme.Accent), Ui.T("Clipboard History", 14, FontWeights.Bold) },
                new UIElement[] { clear });
            var hint = Ui.T("↑↓ choose · Enter paste · Ctrl+1–9 quick paste · Esc close", 10, null, Theme.Tertiary);
            hint.HorizontalAlignment = HorizontalAlignment.Center;

            var grid = new Grid { Margin = new Thickness(14) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(header, 0);
            search.Margin = new Thickness(0, 10, 0, 10);
            Grid.SetRow(search, 1);
            Grid.SetRow(scroll, 2);
            hint.Margin = new Thickness(0, 8, 0, 0);
            Grid.SetRow(hint, 3);
            grid.Children.Add(header);
            grid.Children.Add(search);
            grid.Children.Add(scroll);
            grid.Children.Add(hint);
            Content = grid;

            PreviewKeyDown += OnKey;
            Closing += (s, e) => closing = true;
            Deactivated += (s, e) => { if (IsVisible && !closing) Close(); };
            SourceInitialized += (s, e) => { Theme.StyleWindow(this); Interop.MakeToolWindow(this, noActivate: false); };
            ClipHistory.Changed += Rebuild;
            Closed += (s, e) => { ClipHistory.Changed -= Rebuild; if (instance == this) instance = null; };
        }

        void Open()
        {
            previousWindow = Native.GetForegroundWindow();
            Rebuild();
            Show();
            // Place it under the text cursor of the app you're typing in, or at the mouse pointer.
            var anchor = CaretPoint() ?? MousePoint();
            var area = Interop.WorkAreaAt(anchor);
            var (w, h) = Interop.WindowSizePx(this);
            int x = Math.Max(area.Left + 6, Math.Min(anchor.X, area.Right - w - 6));
            int y = anchor.Y + 6;
            if (y + h > area.Bottom - 6) y = Math.Max(area.Top + 6, anchor.Y - h - 30);
            Interop.PlaceWindowPx(this, x, y);
            Native.ForceForeground(Interop.Handle(this));
            Activate();
            search.Focus();
            Keyboard.Focus(search);
        }

        static Native.POINT MousePoint() { Native.GetCursorPos(out var p); return p; }

        static Native.POINT? CaretPoint()
        {
            IntPtr fg = Native.GetForegroundWindow();
            uint tid = Native.GetWindowThreadProcessId(fg, out _);
            var info = new Native.GUITHREADINFO { cbSize = Marshal.SizeOf<Native.GUITHREADINFO>() };
            if (!Native.GetGUIThreadInfo(tid, ref info) || info.hwndCaret == IntPtr.Zero) return null;
            var pt = new Native.POINT { X = info.rcCaret.Left, Y = info.rcCaret.Bottom };
            if (!Native.ClientToScreen(info.hwndCaret, ref pt)) return null;
            if (pt.X == 0 && pt.Y == 0) return null;
            return pt;
        }

        void Rebuild()
        {
            string q = search.Text.Trim();
            visible = ClipHistory.Items
                .Where(i => q.Length == 0 || (i.IsImage ? (i.Label ?? "") : i.Text).IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0
                    || (i.App ?? "").IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0)
                .OrderByDescending(i => i.Pinned).ThenByDescending(i => i.Date).ToList();
            if (selected >= visible.Count) selected = Math.Max(0, visible.Count - 1);
            list.Children.Clear();
            rows.Clear();
            if (!Prefs.Current.ClipboardOn) { list.Children.Add(Empty("Clipboard history is off", "Turn it on in Perch Settings.")); return; }
            if (visible.Count == 0)
            {
                list.Children.Add(q.Length == 0 ? Empty("Nothing copied yet", "Copy text or images, or take a screenshot.")
                                                : Empty("No matches", "Try a different search."));
                return;
            }
            for (int i = 0; i < visible.Count; i++)
            {
                var r = Row(visible[i], i);
                rows.Add(r);
                list.Children.Add(r);
            }
            Paint();
        }

        UIElement Empty(string title, string sub)
        {
            var v = Ui.V(6, Ui.Icon(Glyph.Clipboard, 28, Theme.Tertiary), Ui.T(title, 13, FontWeights.SemiBold), Ui.Small(sub));
            foreach (FrameworkElement c in v.Children) c.HorizontalAlignment = HorizontalAlignment.Center;
            v.Margin = new Thickness(0, 120, 0, 0);
            return v;
        }

        Border Row(ClipItem item, int index)
        {
            var num = Ui.T(index < 9 ? (index + 1).ToString() : "", 10, FontWeights.SemiBold, Theme.Secondary);
            num.Width = 14;
            num.VerticalAlignment = VerticalAlignment.Top;
            num.Margin = new Thickness(0, 2, 6, 0);

            var content = new StackPanel();
            if (item.IsImage)
            {
                var img = ClipHistory.LoadImage(item.ImageFile, 140);
                var h = new StackPanel { Orientation = Orientation.Horizontal };
                if (img != null)
                {
                    double aspect = img.PixelHeight > 0 ? (double)img.PixelWidth / img.PixelHeight : 1;
                    double ih = Math.Min(70, 150 / Math.Max(aspect, 0.01));
                    h.Children.Add(new Border
                    {
                        CornerRadius = new CornerRadius(5), BorderBrush = Theme.Border, BorderThickness = new Thickness(1),
                        Child = new Image { Source = img, Width = ih * aspect, Height = ih, Stretch = Stretch.UniformToFill },
                        Margin = new Thickness(0, 0, 8, 0),
                    });
                }
                h.Children.Add(Ui.T(item.Label, 12));
                content.Children.Add(h);
            }
            else
            {
                var t = Ui.T(item.Text.Trim(), 12);
                t.TextWrapping = TextWrapping.Wrap;
                t.MaxHeight = 34;
                content.Children.Add(t);
            }
            string meta = (item.Pinned ? "📌 " : "") + (item.App != null && !(item.IsImage && item.App == "Screenshot") ? item.App + " · " : "") + Ui.Relative(item.Date);
            var metaText = Ui.T(meta, 10, null, Theme.Secondary);
            metaText.Margin = new Thickness(0, 3, 0, 0);
            content.Children.Add(metaText);

            var pin = new FlatButton(null, () => { ClipHistory.TogglePin(item); }, Glyph.Pin, "plain") { ToolTip = item.Pinned ? "Unpin" : "Pin" };
            var del = new FlatButton(null, () => { ClipHistory.Remove(item); }, Glyph.Cancel, "plain") { ToolTip = "Remove" };
            var buttons = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Hidden };
            buttons.Children.Add(pin);
            buttons.Children.Add(del);

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(num, 0); Grid.SetColumn(content, 1); Grid.SetColumn(buttons, 2);
            g.Children.Add(num); g.Children.Add(content); g.Children.Add(buttons);

            var row = new Border
            {
                Child = g, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 6, 6, 6), Margin = new Thickness(0, 0, 0, 4),
                Background = Theme.Card, Cursor = Cursors.Hand, Tag = buttons,
                ToolTip = item.IsImage ? item.Label : (item.Text.Length > 400 ? item.Text.Substring(0, 400) + "…" : item.Text),
            };
            row.MouseEnter += (s, e) => buttons.Visibility = Visibility.Visible;
            row.MouseLeave += (s, e) => buttons.Visibility = index == selected ? Visibility.Visible : Visibility.Hidden;
            row.MouseLeftButtonUp += (s, e) => Paste(item);
            return row;
        }

        void Paint()
        {
            for (int i = 0; i < rows.Count; i++)
            {
                bool sel = i == selected;
                rows[i].Background = sel ? Theme.SelectedRow : Theme.Card;
                SetForeground(rows[i], sel);
                ((UIElement)rows[i].Tag).Visibility = sel ? Visibility.Visible : Visibility.Hidden;
            }
            if (selected < rows.Count) rows[selected].BringIntoView();
        }

        static void SetForeground(DependencyObject d, bool selected)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                if (c is TextBlock t && t.FontFamily != Theme.IconFont) t.Foreground = selected ? Theme.OnAccent : (t.FontSize <= 10 ? Theme.Secondary : Theme.Text);
                SetForeground(c, selected);
            }
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            switch (key)
            {
                case Key.Escape: Close(); e.Handled = true; return;
                case Key.Down: selected = Math.Min(selected + 1, Math.Max(visible.Count - 1, 0)); Paint(); e.Handled = true; return;
                case Key.Up: selected = Math.Max(selected - 1, 0); Paint(); e.Handled = true; return;
                case Key.Enter: if (selected < visible.Count) Paste(visible[selected]); e.Handled = true; return;
            }
            if (ctrl && key >= Key.D1 && key <= Key.D9)
            {
                int n = key - Key.D1;
                if (n < visible.Count) Paste(visible[n]);
                e.Handled = true;
            }
        }

        void Paste(ClipItem item)
        {
            ClipHistory.Copy(item);
            IntPtr target = previousWindow;
            Close();
            if (!Prefs.Current.ClipAutoPaste || target == IntPtr.Zero) return;
            Native.ForceForeground(target);
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            t.Tick += (s, e) => { t.Stop(); Typist.Ctrl(0x56); };
            t.Start();
        }
    }
}
