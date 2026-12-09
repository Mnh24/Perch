// Prefs — every setting Perch remembers, saved as JSON in %APPDATA%\Perch\settings.json.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace Perch
{
    public class Snippet
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string Trigger { get; set; } = "";
        public string Text { get; set; } = "";
    }

    public class Prefs
    {
        // Keyboard language switching
        public bool Enabled { get; set; } = true;
        public string Mode { get; set; } = "Ctrl + Alt";
        public bool ShowHUD { get; set; } = true;
        public bool LaunchedBefore { get; set; }

        // Quick tools
        public List<string> HiddenTools { get; set; } = new List<string>();
        public int AwakeMinutes { get; set; }
        public bool AwakeDisplay { get; set; } = true;
        public string ColorFormat { get; set; } = "hex";
        public int SpeedSeconds { get; set; } = 20;
        public double NightStrength { get; set; } = 0.5;
        public bool NightOn { get; set; }
        public double WhitePointStrength { get; set; } = 0.3;
        public List<string> ReduceWhiteDisplays { get; set; } = new List<string>();

        // Clipboard
        public bool ClipboardOn { get; set; } = true;
        public string ClipShortcut { get; set; } = "altV";
        public bool ClipRemember { get; set; } = true;
        public bool ClipScreenshots { get; set; } = true;
        public bool ClipAutoPaste { get; set; } = true;
        public int ClipLimit { get; set; } = 50;

        // Keyboard tools
        public bool SnapOn { get; set; } = true;
        public string SnapKeys { get; set; } = "ctrlAlt";
        public bool AppLanguageOn { get; set; } = true;
        public Dictionary<string, string> AppLanguages { get; set; } = new Dictionary<string, string>();
        public bool FixLayoutOn { get; set; } = true;
        public bool SnippetsOn { get; set; } = true;
        public List<Snippet> Snippets { get; set; } = new List<Snippet>
        {
            new Snippet { Trigger = ";date", Text = "{date}" },
            new Snippet { Trigger = ";time", Text = "{time}" },
            new Snippet { Trigger = ";shrug", Text = "¯\\_(ツ)_/¯" },
        };
        public bool ReverseMouse { get; set; }

        // Extras
        public int TimerMinutes { get; set; } = 25;
        public int DownloadsDays { get; set; } = 30;
        public List<string> Clocks { get; set; } = new List<string>();
        public bool ProcsByMemory { get; set; }

        // ---------- storage ----------
        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Perch");
        static readonly string File_ = Path.Combine(Dir, "settings.json");
        static readonly JsonSerializerOptions Opts = new JsonSerializerOptions { WriteIndented = true };

        public static Prefs Current { get; private set; } = Load();
        static DispatcherTimer saveTimer;

        static Prefs Load()
        {
            try
            {
                if (File.Exists(File_))
                {
                    var p = JsonSerializer.Deserialize<Prefs>(File.ReadAllText(File_), Opts);
                    if (p != null) return p;
                }
            }
            catch { }
            return new Prefs();
        }

        /// Saves shortly after the last change, so dragging a slider doesn't write the file 60 times a second.
        public static void Save()
        {
            if (saveTimer == null)
            {
                saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                saveTimer.Tick += (s, e) => { saveTimer.Stop(); SaveNow(); };
            }
            saveTimer.Stop();
            saveTimer.Start();
        }

        public static void SaveNow()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string tmp = File_ + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Opts));
                File.Move(tmp, File_, true);
            }
            catch { }
        }
    }
}
