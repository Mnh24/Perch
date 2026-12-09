// Ui — theme colours and the small custom controls the dashboard is built from
// (cards, switches, sliders, segmented pickers, sparklines, tool tiles).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Perch
{
    public static class Glyph
    {
        public const string Settings = "", Power = "", Globe = "", Keyboard = "",
            Wifi = "", Monitor = "", Laptop = "", Volume = "", Mute = "",
            Mic = "", MicOff = "", Lock = "", Moon = "", Sun = "",
            Delete = "", Download = "", Copy = "", Paste = "", Pin = "",
            Cancel = "", Add = "", Check = "", Search = "", Timer = "",
            Clock = "", Edit = "", Eye = "", EyeOff = "", Bolt = "",
            Cpu = "", Memory = "", Network = "", Disk = "", Thermo = "",
            Grid = "", Clipboard = "", Note = "", Bluetooth = "", Battery = "",
            Sparkle = "", List = "", Warning = "", Coffee = "", Palette = "",
            Eject = "", Screensaver = "", Speed = "", Snap = "", Language = "",
            TextFix = "", Snippet = "", Mouse = "", Ocr = "", Trash = "",
            Shield = "", Taskbar = "", Desktop = "", Contrast = "", NightLight = "",
            Close = "", ArrowDown = "", ArrowUp = "", Play = "", Refresh = "";
    }

    public static class Theme
    {
        public static bool Dark { get; private set; }
        public static Brush Bg, Card, CardHover, Text, Secondary, Tertiary, Accent, OnAccent, Separator,
            Orange, Red, Green, Gray, Control, ControlHover, Border, SelectedRow;
        public static Color AccentColor;
        public static readonly FontFamily UiFont = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        public static readonly FontFamily MonoFont = new FontFamily("Cascadia Mono, Consolas");
        public static event Action Changed;

        static Brush B(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }
        static Brush B(Color c) { var x = new SolidColorBrush(c); x.Freeze(); return x; }

        public static void Load()
        {
            bool dark = false;
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                dark = (k?.GetValue("AppsUseLightTheme") as int?) == 0;
            }
            catch { }
            AccentColor = Color.FromRgb(0x0A, 0x84, 0xFF);
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
                if (k?.GetValue("AccentColor") is int abgr)
                {
                    var c = Color.FromRgb((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));
                    // Very dark or very light accents are hard to read; keep the default then.
                    double lum = 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;
                    if (lum > 40 && lum < 215) AccentColor = c;
                }
            }
            catch { }
            Dark = dark;
            Accent = B(AccentColor);
            OnAccent = B(255, 255, 255, 255);
            Orange = B(255, 0xFF, 0x9F, 0x0A);
            Red = B(255, 0xFF, 0x45, 0x3A);
            Green = B(255, 0x30, 0xD1, 0x58);
            Gray = B(255, 0x8E, 0x8E, 0x93);
            if (dark)
            {
                Bg = B(255, 0x20, 0x20, 0x22);
                Card = B(255, 0x2C, 0x2C, 0x2F);
                CardHover = B(255, 0x36, 0x36, 0x3A);
                Text = B(255, 0xF5, 0xF5, 0xF7);
                Secondary = B(255, 0xA1, 0xA1, 0xA6);
                Tertiary = B(255, 0x6E, 0x6E, 0x73);
                Separator = B(255, 0x3A, 0x3A, 0x3E);
                Control = B(255, 0x3A, 0x3A, 0x3E);
                ControlHover = B(255, 0x48, 0x48, 0x4D);
                Border = B(255, 0x48, 0x48, 0x4D);
                SelectedRow = B(Color.FromArgb(255, AccentColor.R, AccentColor.G, AccentColor.B));
            }
            else
            {
                Bg = B(255, 0xF3, 0xF3, 0xF5);
                Card = B(255, 0xFF, 0xFF, 0xFF);
                CardHover = B(255, 0xF0, 0xF0, 0xF2);
                Text = B(255, 0x1D, 0x1D, 0x1F);
                Secondary = B(255, 0x6E, 0x6E, 0x73);
                Tertiary = B(255, 0xA1, 0xA1, 0xA6);
                Separator = B(255, 0xE2, 0xE2, 0xE6);
                Control = B(255, 0xE8, 0xE8, 0xEC);
                ControlHover = B(255, 0xDC, 0xDC, 0xE0);
                Border = B(255, 0xD0, 0xD0, 0xD5);
                SelectedRow = B(AccentColor);
            }
            Changed?.Invoke();
        }

        public static Brush WithAlpha(Color c, double a)
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)(a * 255), c.R, c.G, c.B));
            b.Freeze();
            return b;
        }

        /// Dark title bar and rounded corners for a top-level window (Windows 11; harmless elsewhere).
        public static void StyleWindow(Window w, bool rounded = true)
        {
            var h = new System.Windows.Interop.WindowInteropHelper(w).EnsureHandle();
            int dark = Dark ? 1 : 0;
            Native.DwmSetWindowAttribute(h, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
            if (rounded)
            {
                int round = 2;
                Native.DwmSetWindowAttribute(h, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
            }
        }
    }

    public static class Ui
    {
        public static TextBlock T(string text, double size = 12, FontWeight? weight = null, Brush brush = null)
        {
            return new TextBlock
            {
                Text = text ?? "",
                FontSize = size,
                FontFamily = Theme.UiFont,
                FontWeight = weight ?? FontWeights.Normal,
                Foreground = brush ?? Theme.Text,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        public static TextBlock Big(string text) => T(text, 19, FontWeights.Bold);
        public static TextBlock Small(string text) => T(text, 11, null, Theme.Secondary);

        public static TextBlock Wrap(string text, double size = 11, Brush brush = null)
        {
            var t = T(text, size, null, brush ?? Theme.Secondary);
            t.TextWrapping = TextWrapping.Wrap;
            t.TextTrimming = TextTrimming.None;
            return t;
        }

        public static TextBlock Icon(string glyph, double size = 12, Brush brush = null)
        {
            return new TextBlock
            {
                Text = glyph,
                FontFamily = Theme.IconFont,
                FontSize = size,
                Foreground = brush ?? Theme.Secondary,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
        }

        public static StackPanel V(double spacing, params UIElement[] children)
        {
            var p = new StackPanel { Orientation = Orientation.Vertical };
            foreach (var c in children.Where(c => c != null)) { Add(p, c, spacing, false); }
            return p;
        }

        public static StackPanel H(double spacing, params UIElement[] children)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var c in children.Where(c => c != null)) { Add(p, c, spacing, true); }
            return p;
        }

        static void Add(Panel p, UIElement c, double spacing, bool horizontal)
        {
            if (p.Children.Count > 0 && c is FrameworkElement fe)
            {
                var m = fe.Margin;
                fe.Margin = horizontal ? new Thickness(m.Left + spacing, m.Top, m.Right, m.Bottom)
                                       : new Thickness(m.Left, m.Top + spacing, m.Right, m.Bottom);
            }
            p.Children.Add(c);
        }

        /// Left items, then flexible space, then right items.
        public static DockPanel Row(UIElement[] left, UIElement[] right, double spacing = 6)
        {
            var d = new DockPanel { LastChildFill = true };
            if (right != null)
            {
                foreach (var r in right.Where(x => x != null).Reverse())
                {
                    if (r is FrameworkElement fe) fe.Margin = new Thickness(spacing, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom);
                    DockPanel.SetDock(r, Dock.Right);
                    d.Children.Add(r);
                }
            }
            var l = H(spacing, left ?? new UIElement[0]);
            d.Children.Add(l);
            return d;
        }

        public static Border Card(string title, string glyph, UIElement accessory, params UIElement[] content)
        {
            var header = Row(new UIElement[] { Icon(glyph, 11), T(title, 11, FontWeights.SemiBold, Theme.Secondary) },
                             accessory == null ? null : new[] { accessory });
            header.MinHeight = 18;
            var body = V(6, new UIElement[] { header }.Concat(content).ToArray());
            return new Border
            {
                Background = Theme.Card,
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(11),
                Child = body,
            };
        }

        public static Border Separator() => new Border { Height = 1, Background = Theme.Separator, Margin = new Thickness(0, 2, 0, 2) };

        public static TextBox Field(string text, string placeholder = null, bool multiline = false)
        {
            var tb = new TextBox
            {
                Text = text ?? "",
                FontFamily = Theme.UiFont,
                FontSize = 12,
                Background = Theme.Control,
                Foreground = Theme.Text,
                CaretBrush = Theme.Text,
                BorderBrush = Theme.Border,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(5, 4, 5, 4),
                AcceptsReturn = multiline,
                TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
                SelectionBrush = Theme.Accent,
            };
            if (placeholder != null) tb.Loaded += (s, e) => AttachPlaceholder(tb, placeholder);
            return tb;
        }

        static void AttachPlaceholder(TextBox tb, string placeholder)
        {
            if (tb.Tag as string == "placeholder-attached") return;
            var layer = System.Windows.Documents.AdornerLayer.GetAdornerLayer(tb);
            if (layer == null) return;
            tb.Tag = "placeholder-attached";
            var ad = new PlaceholderAdorner(tb, placeholder);
            layer.Add(ad);
            tb.TextChanged += (s, e) => ad.InvalidateVisual();
        }

        sealed class PlaceholderAdorner : System.Windows.Documents.Adorner
        {
            readonly string text;
            public PlaceholderAdorner(TextBox tb, string text) : base(tb) { this.text = text; IsHitTestVisible = false; }
            protected override void OnRender(DrawingContext dc)
            {
                var tb = (TextBox)AdornedElement;
                if (!string.IsNullOrEmpty(tb.Text)) return;
                var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(Theme.UiFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), tb.FontSize,
                    Theme.Tertiary, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(ft, new Point(tb.Padding.Left + 3, tb.Padding.Top + 1));
            }
        }

        /// A context menu with plain items; items with a null label become separators.
        public static ContextMenu Menu(IEnumerable<(string label, bool check, Action action)> items)
        {
            var m = new ContextMenu();
            foreach (var (label, check, action) in items)
            {
                if (label == null) { m.Items.Add(new System.Windows.Controls.Separator()); continue; }
                var mi = new MenuItem { Header = label, IsChecked = check };
                var a = action;
                mi.Click += (s, e) => a?.Invoke();
                m.Items.Add(mi);
            }
            return m;
        }

        public static void ShowMenu(FrameworkElement anchor, IEnumerable<(string, bool, Action)> items)
        {
            var m = Menu(items);
            m.PlacementTarget = anchor;
            m.Placement = PlacementMode.Bottom;
            m.IsOpen = true;
        }

        public static string Pct(double v) => $"{Math.Round(v * 100)}%";

        public static string Bytes(double b, int digits = 1, bool binary = true)
        {
            double k = binary ? 1024 : 1000;
            string[] u = { "B", "KB", "MB", "GB", "TB", "PB" };
            int i = 0;
            while (b >= k && i < u.Length - 1) { b /= k; i++; }
            return i == 0 ? $"{b:0} {u[i]}" : b.ToString(digits == 2 ? "0.##" : "0.#") + " " + u[i];
        }

        public static string Rate(double bytesPerSec) => Bytes(bytesPerSec, 1, false) + "/s";

        public static string Tokens(double n)
        {
            if (n >= 1e9) return (n / 1e9).ToString("0.##") + "B";
            if (n >= 1e6) return (n / 1e6).ToString("0.#") + "M";
            if (n >= 1e3) return (n / 1e3).ToString("0.#") + "K";
            return n.ToString("0");
        }

        public static string Relative(DateTime d)
        {
            var s = DateTime.Now - d;
            if (s.TotalSeconds < 60) return "now";
            if (s.TotalMinutes < 60) return $"{(int)s.TotalMinutes}m ago";
            if (s.TotalHours < 24) return $"{(int)s.TotalHours}h ago";
            return $"{(int)s.TotalDays}d ago";
        }
    }

    /// A flat button: text and/or icon, hover highlight; style "pill", "plain" or "link".
    public class FlatButton : Border
    {
        public event Action Click;
        readonly TextBlock label;
        readonly TextBlock icon;
        readonly string style;
        bool enabled = true;

        public FlatButton(string text, Action click = null, string glyph = null, string style = "pill", double size = 11)
        {
            this.style = style;
            if (click != null) Click += click;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (glyph != null)
            {
                icon = Ui.Icon(glyph, size + 1, style == "pill" ? Theme.Text : Theme.Secondary);
                panel.Children.Add(icon);
            }
            if (!string.IsNullOrEmpty(text))
            {
                label = Ui.T(text, size, style == "link" ? FontWeights.Normal : FontWeights.SemiBold,
                    style == "link" ? Theme.Accent : style == "plain" ? Theme.Secondary : Theme.Text);
                if (glyph != null) label.Margin = new Thickness(5, 0, 0, 0);
                panel.Children.Add(label);
            }
            Child = panel;
            CornerRadius = new CornerRadius(style == "plain" ? 4 : 6);
            Padding = style == "pill" ? new Thickness(9, 3, 9, 4) : new Thickness(3, 1, 3, 1);
            Background = style == "pill" ? Theme.Control : Brushes.Transparent;
            Cursor = Cursors.Hand;
            VerticalAlignment = VerticalAlignment.Center;
            HorizontalAlignment = HorizontalAlignment.Left;
            MouseEnter += (s, e) => { if (enabled) Background = style == "pill" ? Theme.ControlHover : Theme.Control; };
            MouseLeave += (s, e) => Background = style == "pill" ? Theme.Control : Brushes.Transparent;
            MouseLeftButtonUp += (s, e) => { if (enabled) { e.Handled = true; Click?.Invoke(); } };
        }

        public string Text { get => label?.Text; set { if (label != null) label.Text = value; } }
        public string Glyph { set { if (icon != null) icon.Text = value; } }
        public Brush TextBrush { set { if (label != null) label.Foreground = value; if (icon != null) icon.Foreground = value; } }

        public bool Enabled
        {
            get => enabled;
            set { enabled = value; Opacity = value ? 1 : 0.4; Cursor = value ? Cursors.Hand : Cursors.Arrow; }
        }
    }

    /// An on/off switch.
    public class Switch : FrameworkElement
    {
        bool on;
        public event Action<bool> Toggled;
        public Switch(bool on, Action<bool> toggled = null, bool small = true)
        {
            this.on = on;
            if (toggled != null) Toggled += toggled;
            Width = small ? 30 : 38;
            Height = small ? 17 : 21;
            Cursor = Cursors.Hand;
            VerticalAlignment = VerticalAlignment.Center;
            MouseLeftButtonUp += (s, e) => { e.Handled = true; IsOn = !IsOn; Toggled?.Invoke(IsOn); };
        }
        public bool IsOn { get => on; set { if (on != value) { on = value; InvalidateVisual(); } } }
        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight, r = h / 2;
            dc.DrawRoundedRectangle(on ? Theme.Accent : Theme.Control, null, new Rect(0, 0, w, h), r, r);
            double knob = h - 4;
            double x = on ? w - knob - 2 : 2;
            dc.DrawEllipse(Brushes.White, null, new Point(x + knob / 2, h / 2), knob / 2, knob / 2);
        }
    }

    /// A horizontal slider drawn to match the theme. Reports (value, finished-dragging).
    public class SliderX : FrameworkElement
    {
        double value;
        public double Min = 0, Max = 1;
        public event Action<double, bool> Changed;
        bool dragging;

        public SliderX(double value, double min, double max, Action<double, bool> changed)
        {
            Min = min; Max = max; this.value = value;
            if (changed != null) Changed += changed;
            Height = 18;
            MinWidth = 60;
            Cursor = Cursors.Hand;
            VerticalAlignment = VerticalAlignment.Center;
            MouseLeftButtonDown += (s, e) => { dragging = true; CaptureMouse(); Set(e.GetPosition(this).X, false); e.Handled = true; };
            MouseMove += (s, e) => { if (dragging) Set(e.GetPosition(this).X, false); };
            MouseLeftButtonUp += (s, e) => { if (dragging) { dragging = false; ReleaseMouseCapture(); Set(e.GetPosition(this).X, true); } };
        }

        public double Value { get => value; set { if (!dragging) { this.value = value; InvalidateVisual(); } } }

        void Set(double x, bool done)
        {
            double t = Math.Max(0, Math.Min(1, (x - 7) / Math.Max(1, ActualWidth - 14)));
            value = Min + t * (Max - Min);
            InvalidateVisual();
            Changed?.Invoke(value, done);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            double t = Max > Min ? (value - Min) / (Max - Min) : 0;
            t = Math.Max(0, Math.Min(1, t));
            double y = h / 2;
            dc.DrawRoundedRectangle(Theme.Control, null, new Rect(7, y - 2, Math.Max(0, w - 14), 4), 2, 2);
            dc.DrawRoundedRectangle(Theme.Accent, null, new Rect(7, y - 2, Math.Max(0, (w - 14) * t), 4), 2, 2);
            double cx = 7 + (w - 14) * t;
            dc.DrawEllipse(Brushes.White, new Pen(Theme.Border, 1), new Point(cx, y), 7, 7);
        }
    }

    /// A row of options where one is selected.
    public class Segmented : Border
    {
        readonly List<Border> items = new List<Border>();
        int selected;
        public event Action<int> Changed;

        public Segmented(string[] options, int selected, Action<int> changed, double fontSize = 11)
        {
            this.selected = selected;
            if (changed != null) Changed += changed;
            Background = Theme.Control;
            CornerRadius = new CornerRadius(6);
            Padding = new Thickness(2);
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Center;
            var g = new UniformGrid { Rows = 1 };
            for (int i = 0; i < options.Length; i++)
            {
                int idx = i;
                var b = new Border
                {
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(8, 2, 8, 3),
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = options[i], FontSize = fontSize, FontFamily = Theme.UiFont, FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                };
                b.MouseLeftButtonUp += (s, e) => { e.Handled = true; Selected = idx; Changed?.Invoke(idx); };
                items.Add(b);
                g.Children.Add(b);
            }
            Child = g;
            Paint();
        }

        public int Selected { get => selected; set { selected = value; Paint(); } }

        void Paint()
        {
            for (int i = 0; i < items.Count; i++)
            {
                bool on = i == selected;
                items[i].Background = on ? Theme.Accent : Brushes.Transparent;
                ((TextBlock)items[i].Child).Foreground = on ? Theme.OnAccent : Theme.Text;
            }
        }
    }

    /// A small progress bar.
    public class BarX : FrameworkElement
    {
        double value;
        Brush color;
        public BarX() { Height = 5; color = Theme.Accent; }
        public void Set(double v, Brush c = null) { value = v; color = c ?? Theme.Accent; InvalidateVisual(); }
        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRoundedRectangle(Theme.Control, null, new Rect(0, 0, w, h), h / 2, h / 2);
            double t = Math.Max(0, Math.Min(1, value));
            if (t > 0) dc.DrawRoundedRectangle(color, null, new Rect(0, 0, Math.Max(h, w * t), h), h / 2, h / 2);
        }
    }

    /// Per-core CPU bars.
    public class CoreBars : FrameworkElement
    {
        double[] values = new double[0];
        public CoreBars() { Height = 12; }
        public void Set(double[] v) { values = v ?? new double[0]; InvalidateVisual(); }
        protected override void OnRender(DrawingContext dc)
        {
            int n = values.Length;
            if (n == 0) return;
            double w = ActualWidth, h = ActualHeight, gap = n > 24 ? 1 : 2;
            double bw = Math.Max(1, (w - gap * (n - 1)) / n);
            for (int i = 0; i < n; i++)
            {
                double x = i * (bw + gap);
                dc.DrawRectangle(Theme.Control, null, new Rect(x, 0, bw, h));
                double bh = Math.Max(1.5, h * Math.Max(0, Math.Min(1, values[i])));
                dc.DrawRectangle(Theme.Accent, null, new Rect(x, h - bh, bw, bh));
            }
        }
    }

    /// A rolling line chart of recent values, newest at the right.
    public class Sparkline : FrameworkElement
    {
        public const int Cap = 60;
        readonly List<(IList<double> values, Color color, bool fill)> series = new List<(IList<double>, Color, bool)>();
        double? max;
        public Sparkline() { MinHeight = 18; VerticalAlignment = VerticalAlignment.Stretch; }

        public void Set(double? maxValue, params (IList<double> values, Color color, bool fill)[] s)
        {
            max = maxValue;
            series.Clear();
            series.AddRange(s);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            double mx = max ?? series.SelectMany(s => s.values).DefaultIfEmpty(0).Max();
            mx = Math.Max(mx, 1e-6);
            double step = w / (Cap - 1);
            foreach (var (values, color, fill) in series)
            {
                int n = values.Count;
                if (n < 2) continue;
                var pts = new Point[n];
                for (int i = 0; i < n; i++)
                {
                    double v = Math.Max(0, Math.Min(1, values[i] / mx));
                    pts[i] = new Point(w - (n - 1 - i) * step, h * (1 - v) + 0.75);
                }
                if (fill)
                {
                    var g = new StreamGeometry();
                    using (var c = g.Open())
                    {
                        c.BeginFigure(new Point(pts[0].X, h), true, true);
                        c.PolyLineTo(pts, true, true);
                        c.LineTo(new Point(pts[n - 1].X, h), true, true);
                    }
                    g.Freeze();
                    var lg = new LinearGradientBrush(Color.FromArgb(90, color.R, color.G, color.B),
                        Color.FromArgb(5, color.R, color.G, color.B), 90);
                    dc.DrawGeometry(lg, null, g);
                }
                var line = new StreamGeometry();
                using (var c = line.Open())
                {
                    c.BeginFigure(pts[0], false, false);
                    c.PolyLineTo(pts.Skip(1).ToList(), true, true);
                }
                line.Freeze();
                dc.DrawGeometry(null, new Pen(new SolidColorBrush(color), 1.3) { LineJoin = PenLineJoin.Round }, line);
            }
        }
    }

    /// A rolling history of values for the sparklines.
    public class History
    {
        public readonly List<double> Values = new List<double>();
        public void Add(double v) { Values.Add(v); if (Values.Count > Sparkline.Cap) Values.RemoveAt(0); }
        public double Max => Values.Count == 0 ? 0 : Values.Max();
    }

    /// One Quick Tools tile: round icon, title below.
    public class ToolTile : Border
    {
        readonly Border circle;
        readonly TextBlock icon, title;
        readonly Border swatchDot;
        readonly Border eye;
        readonly TextBlock eyeIcon;
        bool on, hover, selected;
        public event Action Click, EyeClick;

        public ToolTile(string glyph, string text)
        {
            icon = Ui.Icon(glyph, 14, Theme.Text);
            swatchDot = new Border { CornerRadius = new CornerRadius(12), Margin = new Thickness(5), Visibility = Visibility.Collapsed };
            circle = new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(0),
                Child = new Grid { Children = { icon, swatchDot } },
            };
            title = Ui.T(text, 10, null, Theme.Secondary);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            title.Margin = new Thickness(0, 4, 0, 0);
            title.MaxWidth = 84;
            eyeIcon = Ui.Icon(Glyph.Eye, 10, Theme.OnAccent);
            eye = new Border
            {
                Width = 17, Height = 17, CornerRadius = new CornerRadius(9), Background = Theme.Accent,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -2, 4, 0), Child = eyeIcon, Visibility = Visibility.Collapsed, Cursor = Cursors.Hand,
            };
            eye.MouseLeftButtonUp += (s, e) => { e.Handled = true; EyeClick?.Invoke(); };
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(circle);
            stack.Children.Add(title);
            Child = new Grid { Children = { stack, eye } };
            Padding = new Thickness(0, 4, 0, 4);
            Background = Brushes.Transparent;
            Cursor = Cursors.Hand;
            ToolTip = text;
            MouseEnter += (s, e) => { hover = true; Paint(); };
            MouseLeave += (s, e) => { hover = false; Paint(); };
            MouseLeftButtonUp += (s, e) => { e.Handled = true; Click?.Invoke(); };
            Paint();
        }

        public void Update(string glyph, string text, bool on, bool selected, bool editing, bool hidden, Color? swatch)
        {
            icon.Text = glyph;
            title.Text = text;
            this.on = on;
            this.selected = selected;
            Opacity = editing && hidden ? 0.35 : 1;
            eye.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
            eye.Background = hidden ? Theme.Gray : Theme.Accent;
            eyeIcon.Text = hidden ? Glyph.EyeOff : Glyph.Eye;
            if (swatch.HasValue)
            {
                swatchDot.Background = new SolidColorBrush(swatch.Value);
                swatchDot.Visibility = Visibility.Visible;
                icon.Visibility = Visibility.Collapsed;
            }
            else
            {
                swatchDot.Visibility = Visibility.Collapsed;
                icon.Visibility = Visibility.Visible;
            }
            Paint();
        }

        void Paint()
        {
            circle.Background = on ? Theme.Accent : hover ? Theme.ControlHover : Theme.Control;
            icon.Foreground = on ? Theme.OnAccent : Theme.Text;
            circle.BorderBrush = Theme.Accent;
            circle.BorderThickness = new Thickness(selected ? 2 : 0);
        }
    }
}
