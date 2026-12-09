// Displays — every screen with its name, resolution choices, brightness (DDC/CI for external monitors,
// WMI for laptop panels), input switching, and colour (Night Light warmth and Reduce White Point,
// done with the display's gamma ramp).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;

namespace Perch
{
    public class ModeOption
    {
        public int Width, Height, Frequency;
        public string Id => $"{Width}x{Height}";
        public string Label => $"{Width} × {Height}";
    }

    public class DisplayInfo
    {
        public string Device;        // \\.\DISPLAY1
        public string Name;
        public bool Builtin;
        public bool Primary;
        public List<ModeOption> Modes = new List<ModeOption>();
        public string CurrentMode;
        public double Brightness;
        public bool CanBrightness, BrightnessKnown;
        public bool CanInput;
        public int? Input;
        public string WmiInstance;   // laptop panel
    }

    public static class MonitorInputs
    {
        public static readonly (int value, string name)[] All =
        {
            (0x11, "HDMI 1"), (0x12, "HDMI 2"), (0x0F, "DisplayPort 1"), (0x10, "DisplayPort 2"), (0x1B, "USB-C"), (0x01, "VGA"), (0x03, "DVI"),
        };
        public static string Name(int? v) => v.HasValue ? All.FirstOrDefault(a => a.value == v.Value).name ?? "Input" : "Input";
    }

    public static class Displays
    {
        public static List<DisplayInfo> List = new List<DisplayInfo>();
        public static event Action Changed;
        static readonly object ddcGate = new object();

        // ---------- listing ----------

        static List<(string instance, string name)> wmiCache;
        static List<string> internalCache;

        /// reloadNames: read monitor names from WMI again (slow; only needed when screens change).
        public static void Refresh(bool reloadNames = false)
        {
            var list = new List<DisplayInfo>();
            if (reloadNames || wmiCache == null) { wmiCache = WmiMonitors(); internalCache = WmiBrightnessInstances(); }
            var wmi = wmiCache;
            var internalNames = internalCache;
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hmon, IntPtr hdc, ref Native.RECT r, IntPtr d) =>
            {
                var mi = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
                if (!Native.GetMonitorInfo(hmon, ref mi)) return true;
                var info = new DisplayInfo { Device = mi.szDevice, Primary = (mi.dwFlags & 1) != 0 };
                // Monitor name and hardware id
                var dd = new Native.DISPLAY_DEVICE { cb = Marshal.SizeOf<Native.DISPLAY_DEVICE>() };
                string hwId = null;
                if (Native.EnumDisplayDevices(mi.szDevice, 0, ref dd, 1))
                {
                    info.Name = dd.DeviceString;
                    hwId = ModelFromInterface(dd.DeviceID);
                }
                if (hwId != null)
                {
                    var match = wmi.FirstOrDefault(w => w.instance.IndexOf(hwId, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (!string.IsNullOrWhiteSpace(match.name)) info.Name = match.name;
                    var inst = internalNames.FirstOrDefault(n => n.IndexOf(hwId, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (inst != null) { info.Builtin = true; info.WmiInstance = inst; }
                }
                if (string.IsNullOrWhiteSpace(info.Name) || info.Name == "Generic PnP Monitor")
                    info.Name = info.Builtin ? "Built-in Display" : "Display " + mi.szDevice.Replace(@"\\.\DISPLAY", "");
                // Resolutions
                var cur = new Native.DEVMODE { dmSize = (short)Marshal.SizeOf<Native.DEVMODE>() };
                if (Native.EnumDisplaySettings(mi.szDevice, Native.ENUM_CURRENT_SETTINGS, ref cur))
                    info.CurrentMode = $"{cur.dmPelsWidth}x{cur.dmPelsHeight}";
                var modes = new Dictionary<string, ModeOption>();
                var dm = new Native.DEVMODE { dmSize = (short)Marshal.SizeOf<Native.DEVMODE>() };
                for (int i = 0; Native.EnumDisplaySettings(mi.szDevice, i, ref dm); i++)
                {
                    if (dm.dmBitsPerPel < 24 || dm.dmPelsWidth < 800) continue;
                    var m = new ModeOption { Width = dm.dmPelsWidth, Height = dm.dmPelsHeight, Frequency = dm.dmDisplayFrequency };
                    // Prefer the current refresh rate, else the highest.
                    if (!modes.TryGetValue(m.Id, out var have) || (m.Frequency == cur.dmDisplayFrequency) ||
                        (have.Frequency != cur.dmDisplayFrequency && m.Frequency > have.Frequency))
                        modes[m.Id] = m;
                }
                info.Modes = modes.Values.OrderByDescending(m => m.Width * m.Height).ToList();
                list.Add(info);
                return true;
            }, IntPtr.Zero);
            // Keep known brightness until it's read again.
            foreach (var d in list)
            {
                var old = List.FirstOrDefault(o => o.Device == d.Device);
                if (old != null)
                {
                    d.Brightness = old.Brightness; d.CanBrightness = old.CanBrightness; d.BrightnessKnown = old.BrightnessKnown;
                    d.CanInput = old.CanInput; d.Input = old.Input;
                }
            }
            List = list.OrderByDescending(d => d.Builtin).ThenByDescending(d => d.Primary).ToList();
            Changed?.Invoke();
            Task.Run(ReadHardware);
        }

        /// "\\?\DISPLAY#DELA0B1#5&2b3f..." → "DELA0B1" (matches WMI's "DISPLAY\DELA0B1\5&2b3f...").
        static string ModelFromInterface(string deviceId)
        {
            if (string.IsNullOrEmpty(deviceId)) return null;
            var parts = deviceId.Split('#');
            return parts.Length >= 3 ? parts[1] + "\\" + parts[2] : null;
        }

        static List<(string instance, string name)> WmiMonitors()
        {
            var list = new List<(string, string)>();
            try
            {
                using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName, UserFriendlyName FROM WmiMonitorID");
                foreach (ManagementObject o in s.Get())
                {
                    string inst = o["InstanceName"] as string ?? "";
                    string name = "";
                    if (o["UserFriendlyName"] is ushort[] chars) name = new string(chars.TakeWhile(c => c != 0).Select(c => (char)c).ToArray());
                    list.Add((inst, name));
                }
            }
            catch { }
            return list;
        }

        static List<string> WmiBrightnessInstances()
        {
            var list = new List<string>();
            try
            {
                using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName FROM WmiMonitorBrightness");
                foreach (ManagementObject o in s.Get()) list.Add(o["InstanceName"] as string ?? "");
            }
            catch { }
            return list;
        }

        // ---------- brightness and input (slow: off the UI thread) ----------

        static List<IntPtr> PhysicalMonitors(string device)
        {
            var result = new List<IntPtr>();
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hmon, IntPtr hdc, ref Native.RECT r, IntPtr d) =>
            {
                var mi = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
                if (!Native.GetMonitorInfo(hmon, ref mi) || mi.szDevice != device) return true;
                if (Native.GetNumberOfPhysicalMonitorsFromHMONITOR(hmon, out uint n) && n > 0)
                {
                    var arr = new Native.PHYSICAL_MONITOR[n];
                    if (Native.GetPhysicalMonitorsFromHMONITOR(hmon, n, arr)) result.AddRange(arr.Select(a => a.hPhysicalMonitor));
                }
                return true;
            }, IntPtr.Zero);
            return result;
        }

        static void ReadHardware()
        {
            lock (ddcGate)
            {
                foreach (var d in List.ToList())
                {
                    double brightness = 0; bool can = false; bool canInput = false; int? input = null;
                    if (d.Builtin)
                    {
                        try
                        {
                            using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness, InstanceName FROM WmiMonitorBrightness");
                            foreach (ManagementObject o in s.Get())
                            {
                                if ((o["InstanceName"] as string) != d.WmiInstance) continue;
                                brightness = Convert.ToDouble(o["CurrentBrightness"]) / 100;
                                can = true;
                            }
                        }
                        catch { }
                    }
                    else
                    {
                        foreach (var h in PhysicalMonitors(d.Device))
                        {
                            try
                            {
                                if (!can && Native.GetVCPFeatureAndVCPFeatureReply(h, 0x10, IntPtr.Zero, out uint cur, out uint max) && max > 0)
                                {
                                    brightness = (double)cur / max;
                                    can = true;
                                }
                                if (!canInput && Native.GetVCPFeatureAndVCPFeatureReply(h, 0x60, IntPtr.Zero, out uint inp, out _))
                                {
                                    canInput = true;
                                    input = (int)(inp & 0xFF);
                                }
                            }
                            finally { Native.DestroyPhysicalMonitor(h); }
                        }
                    }
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        d.Brightness = brightness; d.CanBrightness = can; d.BrightnessKnown = true;
                        d.CanInput = canInput; d.Input = input;
                        Changed?.Invoke();
                    }));
                }
            }
        }

        static readonly Dictionary<string, double> pendingBrightness = new Dictionary<string, double>();
        static bool brightnessWorker;

        /// Sliders call this often; the monitor gets the latest value once the previous write finishes.
        public static void SetBrightness(DisplayInfo d, double v)
        {
            d.Brightness = v;
            lock (pendingBrightness)
            {
                pendingBrightness[d.Device] = v;
                if (brightnessWorker) return;
                brightnessWorker = true;
            }
            Task.Run(() =>
            {
                while (true)
                {
                    string device; double value;
                    lock (pendingBrightness)
                    {
                        if (pendingBrightness.Count == 0) { brightnessWorker = false; return; }
                        var kv = pendingBrightness.First();
                        device = kv.Key; value = kv.Value;
                        pendingBrightness.Remove(device);
                    }
                    var disp = List.FirstOrDefault(x => x.Device == device);
                    if (disp == null) continue;
                    lock (ddcGate)
                    {
                        if (disp.Builtin)
                        {
                            try
                            {
                                using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods");
                                foreach (ManagementObject o in s.Get())
                                {
                                    if ((o["InstanceName"] as string) != disp.WmiInstance) continue;
                                    o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)Math.Round(value * 100) });
                                }
                            }
                            catch { }
                        }
                        else
                        {
                            foreach (var h in PhysicalMonitors(device))
                            {
                                try
                                {
                                    if (Native.GetVCPFeatureAndVCPFeatureReply(h, 0x10, IntPtr.Zero, out _, out uint max) && max > 0)
                                        Native.SetVCPFeature(h, 0x10, (uint)Math.Round(value * max));
                                }
                                finally { Native.DestroyPhysicalMonitor(h); }
                            }
                        }
                    }
                }
            });
        }

        public static void SetInput(DisplayInfo d, int value)
        {
            d.Input = value;
            Changed?.Invoke();
            Task.Run(() =>
            {
                lock (ddcGate)
                {
                    foreach (var h in PhysicalMonitors(d.Device))
                    {
                        try { Native.SetVCPFeature(h, 0x60, (uint)value); }
                        finally { Native.DestroyPhysicalMonitor(h); }
                    }
                }
            });
        }

        public static void SetMode(DisplayInfo d, ModeOption m)
        {
            var dm = new Native.DEVMODE { dmSize = (short)Marshal.SizeOf<Native.DEVMODE>() };
            if (!Native.EnumDisplaySettings(d.Device, Native.ENUM_CURRENT_SETTINGS, ref dm)) return;
            dm.dmPelsWidth = m.Width;
            dm.dmPelsHeight = m.Height;
            dm.dmDisplayFrequency = m.Frequency;
            dm.dmFields = Native.DM_PELSWIDTH | Native.DM_PELSHEIGHT | Native.DM_DISPLAYFREQUENCY;
            int r = Native.ChangeDisplaySettingsEx(d.Device, ref dm, IntPtr.Zero, Native.CDS_UPDATEREGISTRY, IntPtr.Zero);
            if (r != Native.DISP_CHANGE_SUCCESSFUL) Hud.Show("⚠", "Couldn't change the resolution");
            Refresh();
        }

        // ---------- colour: Night Light warmth and Reduce White Point (gamma ramp) ----------

        public static bool ReduceWhite(DisplayInfo d) => Prefs.Current.ReduceWhiteDisplays.Contains(d.Device);

        public static void SetReduceWhite(DisplayInfo d, bool on)
        {
            var l = Prefs.Current.ReduceWhiteDisplays;
            l.Remove(d.Device);
            if (on) l.Add(d.Device);
            Prefs.Save();
            ApplyGamma();
            Changed?.Invoke();
        }

        /// Warmth (0..1) as red/green/blue multipliers, roughly 6500K → 2700K.
        static (double r, double g, double b) Warmth(double s)
        {
            return (1.0, 1.0 - 0.28 * s, 1.0 - 0.62 * s);
        }

        /// Writes the combined colour adjustment to every display. Windows limits how far a ramp may
        /// stray from normal, so very strong settings are softened until it accepts them.
        public static void ApplyGamma()
        {
            var p = Prefs.Current;
            foreach (var d in List.Count > 0 ? List : new List<DisplayInfo>())
            {
                double r = 1, g = 1, b = 1;
                if (p.NightOn) { var w = Warmth(p.NightStrength); r *= w.r; g *= w.g; b *= w.b; }
                double white = p.ReduceWhiteDisplays.Contains(d.Device) ? p.WhitePointStrength : 0;
                IntPtr hdc = Native.CreateDC(null, d.Device, null, IntPtr.Zero);
                if (hdc == IntPtr.Zero) continue;
                try
                {
                    for (double soften = 1.0; soften >= 0; soften -= 0.1)
                    {
                        double rr = 1 - (1 - r) * soften, gg = 1 - (1 - g) * soften, bb = 1 - (1 - b) * soften;
                        double top = 1 - white * soften;
                        if (SetRamp(hdc, rr * top, gg * top, bb * top)) break;
                    }
                }
                finally { Native.DeleteDC(hdc); }
            }
        }

        static bool SetRamp(IntPtr hdc, double r, double g, double b)
        {
            var ramp = new ushort[768];
            for (int i = 0; i < 256; i++)
            {
                double v = i / 255.0 * 65535;
                ramp[i] = (ushort)Math.Min(65535, v * r);
                ramp[256 + i] = (ushort)Math.Min(65535, v * g);
                ramp[512 + i] = (ushort)Math.Min(65535, v * b);
            }
            return Native.SetDeviceGammaRamp(hdc, ramp);
        }

        public static void ResetGamma()
        {
            foreach (var d in List)
            {
                IntPtr hdc = Native.CreateDC(null, d.Device, null, IntPtr.Zero);
                if (hdc == IntPtr.Zero) continue;
                SetRamp(hdc, 1, 1, 1);
                Native.DeleteDC(hdc);
            }
        }
    }
}
