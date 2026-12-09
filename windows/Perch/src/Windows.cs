// Windows — Settings, Keyboard Languages (add / remove) and Text Snippets.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Perch
{
    /// Common look for Perch's ordinary windows.
    public abstract class PerchWindow : Window
    {
        protected PerchWindow(string title, double width, double height)
        {
            Title = title;
            Width = width;
            if (height > 0) Height = height; else SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Theme.Bg;
            Foreground = Theme.Text;
            FontFamily = Theme.UiFont;
            try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/perch.ico")); } catch { }
            SourceInitialized += (s, e) => Theme.StyleWindow(this, false);
        }

        protected static Border Group(string title, params UIElement[] rows)
        {
            var v = Ui.V(10, rows);
            var box = new Border { Background = Theme.Card, CornerRadius = new CornerRadius(10), Padding = new Thickness(12), Child = v };
            if (title == null) return box;
            var t = Ui.T(title, 12, FontWeights.SemiBold, Theme.Secondary);
            t.Margin = new Thickness(2, 0, 0, 6);
            return new Border { Child = Ui.V(0, t, box) };
        }

        protected static UIElement Toggle(string label, bool on, Action<bool> changed)
        {
            var l = Ui.Wrap(label, 12, Theme.Text);
            l.Margin = new Thickness(0, 0, 10, 0);
            var d = new DockPanel();
            var sw = new Switch(on, changed, false);
            DockPanel.SetDock(sw, Dock.Right);
            d.Children.Add(sw);
            d.Children.Add(l);
            return d;
        }

        protected static UIElement Labeled(string label, UIElement control)
        {
            var d = new DockPanel();
            DockPanel.SetDock(control, Dock.Right);
            d.Children.Add(control);
            d.Children.Add(Ui.T(label, 12));
            return d;
        }

        public static void Present(Window w)
        {
            Dashboard.HideIfOpen();
            if (!w.IsVisible) w.Show();
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            Native.ForceForeground(Interop.Handle(w));
            w.Activate();
        }
    }

    public class SettingsWindow : PerchWindow
    {
        static SettingsWindow instance;
        readonly ContentControl body = new ContentControl();

        public static void ShowWindow()
        {
            if (instance == null) instance = new SettingsWindow();
            instance.Build();
            Present(instance);
        }

        SettingsWindow() : base("Perch", 500, 0)
        {
            Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = SystemParameters.WorkArea.Height - 80 };
            Closing += (s, e) => { e.Cancel = true; Hide(); };
            Langs.Changed += () => { if (IsVisible) Build(); };
            Theme.Changed += () => { Background = Theme.Bg; if (IsVisible) Build(); };
        }

        void Build()
        {
            var p = Prefs.Current;
            var header = Ui.H(12, Ui.Icon(Glyph.Globe, 32, Theme.Accent),
                Ui.V(2, Ui.T("Perch", 20, FontWeights.Bold), Ui.Small("Your PC's toolbox in the system tray")));

            var warn = !Hooks.Installed ? WarnBox("Keyboard hooks are blocked", "Perch couldn't watch the keyboard. Restarting Perch usually fixes it; security software can also block it.") : null;

            var general = Group(null,
                Toggle("Enabled", p.Enabled, on => { p.Enabled = on; Prefs.Save(); Tray.Update(); }),
                Labeled("Shortcut", new Segmented(ShortcutModes.All, Math.Max(0, Array.IndexOf(ShortcutModes.All, p.Mode)),
                    i => { p.Mode = ShortcutModes.All[i]; Prefs.Save(); })),
                Ui.Wrap("If you pick Alt + Shift or Ctrl + Shift, turn off Windows' own switching shortcut so it doesn't switch twice."),
                new FlatButton("Windows input language hot keys…", () => Shell.Run("rundll32.exe", "Shell32.dll,Control_RunDLL input.dll,,{C07337D3-DB2C-4D0B-9A93-B722A6C106E2}"), style: "link"),
                Toggle("Show language popup when switching", p.ShowHUD, on => { p.ShowHUD = on; Prefs.Save(); }),
                Toggle("Start at login", Startup.Enabled, on => Startup.Enabled = on));

            var langRows = new List<UIElement>();
            foreach (var l in Langs.Languages)
            {
                bool on = l.Id == Langs.CurrentId;
                var lang = l;
                var chip = new Border
                {
                    Width = 32, Height = 20, CornerRadius = new CornerRadius(4), Background = on ? Theme.Accent : Theme.Control,
                    Child = new TextBlock { Text = l.Short, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = on ? Theme.OnAccent : Theme.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                };
                var row = Ui.Row(new UIElement[] { chip, Ui.T(l.Name, 12) }, on ? new UIElement[] { Ui.Icon(Glyph.Check, 12, Theme.Accent) } : null);
                row.Cursor = Cursors.Hand;
                row.Background = Brushes.Transparent;
                row.MouseLeftButtonUp += (s, e) => { Langs.Select(lang); Build(); };
                langRows.Add(row);
            }
            langRows.Add(new FlatButton("Add or remove languages…", LanguagesWindow.ShowWindow, style: "link"));
            var languages = Group("Your languages", langRows.ToArray());

            var whitePct = Ui.T($"{Math.Round(p.WhitePointStrength * 100)}%", 12);
            whitePct.Width = 40;
            whitePct.TextAlignment = TextAlignment.Right;
            var whiteSlider = new SliderX(p.WhitePointStrength, 0.1, 0.6, (val, done) =>
            {
                p.WhitePointStrength = val;
                whitePct.Text = $"{Math.Round(val * 100)}%";
                Displays.ApplyGamma();
                if (done) Prefs.Save();
            }) { Width = 200 };
            var tools = Group("Tools", Labeled("Reduce White Point strength", Ui.H(6, whiteSlider, whitePct)));

            var shortcutLabel = ClipHistory.Shortcuts.FirstOrDefault(s => s.id == p.ClipShortcut).label ?? "Alt + V";
            var shortcutButton = new FlatButton(shortcutLabel + "  ▾", null);
            shortcutButton.Click += () => Ui.ShowMenu(shortcutButton, ClipHistory.Shortcuts.Select(s => (s.label, s.id == p.ClipShortcut,
                (Action)(() => { p.ClipShortcut = s.id; Prefs.Save(); ClipHistory.SettingsChanged(); Build(); }))));
            int[] limits = { 25, 50, 100, 200 };
            var clip = Group("Clipboard History",
                Toggle("Keep clipboard history (text and images; items that password managers mark as private are skipped)", p.ClipboardOn,
                    on => { p.ClipboardOn = on; Prefs.Save(); ClipHistory.SettingsChanged(); }),
                Labeled("Open history with", shortcutButton),
                Ui.Wrap("Win + V is Windows' own clipboard history; choosing it here replaces that with Perch's."),
                Toggle("Remember history after restarting the PC", p.ClipRemember, on => { p.ClipRemember = on; Prefs.Save(); ClipHistory.SettingsChanged(); }),
                Toggle("Add screenshots too (Win + PrtScn files and Win + Shift + S snips)", p.ClipScreenshots, on => { p.ClipScreenshots = on; Prefs.Save(); ClipHistory.SettingsChanged(); }),
                Toggle("Type the picked item into the app you're using", p.ClipAutoPaste, on => { p.ClipAutoPaste = on; Prefs.Save(); }),
                Labeled("Items to keep", new Segmented(limits.Select(x => x.ToString()).ToArray(), Math.Max(0, Array.IndexOf(limits, p.ClipLimit)),
                    i => { p.ClipLimit = limits[i]; Prefs.Save(); ClipHistory.SettingsChanged(); })));

            var footer = Ui.Row(new UIElement[] { Ui.Small("Tip: press both keys together, then let go.") },
                new UIElement[] { new FlatButton("Quit Perch", Program.Quit) });

            var v = Ui.V(16, header, warn, general, languages, tools, clip, footer);
            v.Margin = new Thickness(20);
            body.Content = v;
        }

        static UIElement WarnBox(string title, string text)
        {
            return new Border
            {
                Background = Theme.WithAlpha(Color.FromRgb(0xFF, 0x9F, 0x0A), 0.15), CornerRadius = new CornerRadius(8), Padding = new Thickness(10),
                Child = Ui.H(10, Ui.Icon(Glyph.Warning, 16, Theme.Orange), Ui.V(2, Ui.T(title, 12, FontWeights.Bold), Ui.Wrap(text))),
            };
        }
    }

    public class LanguagesWindow : PerchWindow
    {
        static LanguagesWindow instance;
        readonly StackPanel mine = new StackPanel();
        readonly StackPanel addable = new StackPanel();
        readonly TextBox search;
        readonly TextBlock count;
        List<Langs.AddableLang> all = new List<Langs.AddableLang>();
        bool busy;

        public static void ShowWindow()
        {
            if (instance == null) instance = new LanguagesWindow();
            instance.Reload();
            Present(instance);
        }

        LanguagesWindow() : base("Keyboard Languages", 460, 640)
        {
            search = Ui.Field("", "Search languages (e.g. Arabic, Kurdish, French)");
            search.TextChanged += (s, e) => Filter();
            count = Ui.Small("");
            var mineBox = new Border { Background = Theme.Card, CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Child = mine };
            var list = new ScrollViewer { Content = addable, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var listBox = new Border { Background = Theme.Card, CornerRadius = new CornerRadius(8), Padding = new Thickness(6), Child = list };

            var g = new Grid { Margin = new Thickness(20) };
            for (int i = 0; i < 6; i++) g.RowDefinitions.Add(new RowDefinition { Height = i == 4 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            var h1 = Ui.T("Your languages", 14, FontWeights.SemiBold);
            var h2 = Ui.T("Add a language", 14, FontWeights.SemiBold);
            h1.Margin = new Thickness(0, 0, 0, 8);
            mineBox.Margin = new Thickness(0, 0, 0, 14);
            h2.Margin = new Thickness(0, 0, 0, 8);
            search.Margin = new Thickness(0, 0, 0, 8);
            var footer = Ui.Row(new UIElement[] { count }, new UIElement[] { new FlatButton("Open Language Settings…", Langs.OpenKeyboardSettings, style: "link") });
            footer.Margin = new Thickness(0, 8, 0, 0);
            UIElement[] rows = { h1, mineBox, h2, search, listBox, footer };
            for (int i = 0; i < rows.Length; i++) { Grid.SetRow(rows[i], i); g.Children.Add(rows[i]); }
            Content = g;
            Closing += (s, e) => { e.Cancel = true; Hide(); };
            Langs.Changed += () => { if (IsVisible) BuildMine(); };
        }

        void Reload()
        {
            BuildMine();
            all = Langs.Addable();
            Filter();
        }

        void BuildMine()
        {
            mine.Children.Clear();
            foreach (var l in Langs.Languages)
            {
                var lang = l;
                var remove = new FlatButton(null, () =>
                {
                    busy = true; BuildMine();
                    Langs.Remove(lang, () => { busy = false; Reload(); });
                }, Glyph.Cancel, "plain") { ToolTip = Langs.Languages.Count <= 1 ? "Keep at least one language" : $"Remove {l.Name}", Enabled = Langs.Languages.Count > 1 && !busy };
                remove.TextBrush = Theme.Red;
                mine.Children.Add(Row(l.Short, l.Name, l.Language != l.Name ? l.Language : null, l.Id == Langs.CurrentId, remove));
            }
            if (busy) mine.Children.Add(Ui.Small("Updating Windows' language list…"));
        }

        static UIElement Row(string shortText, string name, string sub, bool on, UIElement action)
        {
            var chip = new Border
            {
                Width = 32, Height = 20, CornerRadius = new CornerRadius(4), Background = on ? Theme.Accent : Theme.Control, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = shortText, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = on ? Theme.OnAccent : Theme.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            var text = sub == null ? (UIElement)Ui.T(name, 12) : Ui.V(1, Ui.T(name, 12), Ui.Small(sub));
            var r = Ui.Row(new UIElement[] { chip, text }, new[] { action }, 10);
            r.Margin = new Thickness(0, 3, 0, 3);
            return r;
        }

        void Filter()
        {
            string q = search.Text.Trim();
            var items = all.Where(a => q.Length == 0 || a.Name.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0
                || (a.Native_ ?? "").IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0
                || a.Tag.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).Take(250).ToList();
            addable.Children.Clear();
            foreach (var a in items)
            {
                var lang = a;
                var add = new FlatButton(null, () =>
                {
                    busy = true; BuildMine();
                    Langs.Add(lang.Tag, () => { busy = false; Reload(); });
                }, Glyph.Add, "plain") { ToolTip = $"Add {a.Name}", Enabled = !busy };
                add.TextBrush = Theme.Green;
                string code = a.Tag.Split('-')[0].ToUpperInvariant();
                addable.Children.Add(Row(code.Length > 3 ? code.Substring(0, 3) : code, a.Name, a.Native_ != a.Name ? a.Native_ : null, false, add));
            }
            count.Text = $"{all.Count} more available";
        }
    }

    public class SnippetsWindow : PerchWindow
    {
        static SnippetsWindow instance;
        readonly StackPanel list = new StackPanel();

        public static void ShowWindow()
        {
            if (instance == null) instance = new SnippetsWindow();
            instance.Build();
            Present(instance);
        }

        SnippetsWindow() : base("Text Snippets", 560, 500)
        {
            var title = Ui.T("Text Snippets", 14, FontWeights.SemiBold);
            var about = Ui.Wrap("Type the code anywhere and it's replaced with the text. You can use {date}, {time} and {clipboard} in the text.");
            var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var on = new Switch(Prefs.Current.SnippetsOn, v => { Prefs.Current.SnippetsOn = v; Prefs.Save(); Tools.NotifyChanged(); }, false);
            var bar = Ui.Row(new UIElement[] { new FlatButton("Add snippet", () =>
                {
                    Prefs.Current.Snippets.Add(new Snippet { Trigger = ";", Text = "" });
                    Prefs.Save();
                    Build();
                }, Glyph.Add) },
                new UIElement[] { Ui.T("Snippets on", 12), on });
            var tip = Ui.Wrap("Tip: start codes with ; or another character you rarely type, so they don't trigger by accident.");

            var g = new Grid { Margin = new Thickness(20) };
            for (int i = 0; i < 5; i++) g.RowDefinitions.Add(new RowDefinition { Height = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            about.Margin = new Thickness(0, 6, 0, 10);
            bar.Margin = new Thickness(0, 10, 0, 6);
            UIElement[] rows = { title, about, scroll, bar, tip };
            for (int i = 0; i < rows.Length; i++) { Grid.SetRow(rows[i], i); g.Children.Add(rows[i]); }
            Content = g;
            Closing += (s, e) => { e.Cancel = true; Prefs.Save(); Hide(); };
        }

        void Build()
        {
            list.Children.Clear();
            foreach (var sn in Prefs.Current.Snippets.ToList())
            {
                var s = sn;
                var trigger = Ui.Field(s.Trigger, "Code, e.g. ;mail");
                trigger.Width = 130;
                trigger.FontFamily = Theme.MonoFont;
                trigger.VerticalAlignment = VerticalAlignment.Top;
                trigger.TextChanged += (a, b) => { s.Trigger = trigger.Text; Prefs.Save(); };
                var text = Ui.Field(s.Text, null, true);
                text.MinHeight = 46;
                text.MaxHeight = 90;
                text.Margin = new Thickness(8, 0, 8, 0);
                text.TextChanged += (a, b) => { s.Text = text.Text; Prefs.Save(); };
                var remove = new FlatButton(null, () => { Prefs.Current.Snippets.Remove(s); Prefs.Save(); Build(); }, Glyph.Cancel, "plain") { VerticalAlignment = VerticalAlignment.Top };
                remove.TextBrush = Theme.Red;
                var d = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                DockPanel.SetDock(trigger, Dock.Left);
                DockPanel.SetDock(remove, Dock.Right);
                d.Children.Add(trigger);
                d.Children.Add(remove);
                d.Children.Add(text);
                list.Children.Add(d);
            }
            if (Prefs.Current.Snippets.Count == 0) list.Children.Add(Ui.Small("No snippets yet."));
        }
    }
}
