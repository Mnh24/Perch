// Interop — window placement in physical pixels, tool-window styles and shell helpers.

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace Perch
{
    public static class Interop
    {
        const int GWL_EXSTYLE = -20;
        const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000, WS_EX_APPWINDOW = 0x40000;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);

        public static IntPtr Handle(Window w) => new WindowInteropHelper(w).EnsureHandle();

        /// Keeps a window out of Alt+Tab; optionally never takes focus and lets clicks pass through.
        public static void MakeToolWindow(Window w, bool clickThrough = false, bool noActivate = true)
        {
            var h = Handle(w);
            long ex = (long)GetWindowLongPtr(h, GWL_EXSTYLE);
            ex |= WS_EX_TOOLWINDOW;
            ex &= ~WS_EX_APPWINDOW;
            if (noActivate) ex |= WS_EX_NOACTIVATE;
            if (clickThrough) ex |= WS_EX_TRANSPARENT | WS_EX_LAYERED;
            SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ex));
        }

        public static Native.RECT WorkAreaAt(Native.POINT pt)
        {
            IntPtr mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
            var mi = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
            Native.GetMonitorInfo(mon, ref mi);
            return mi.rcWork;
        }

        public static Native.RECT WorkAreaAtCursor()
        {
            Native.GetCursorPos(out var pt);
            return WorkAreaAt(pt);
        }

        public static (int w, int h) WindowSizePx(Window w)
        {
            Native.GetWindowRect(Handle(w), out var r);
            return (r.Width, r.Height);
        }

        public static void PlaceWindowPx(Window w, int x, int y)
        {
            Native.SetWindowPos(Handle(w), IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }

        public static void SetBoundsPx(Window w, int x, int y, int width, int height)
        {
            Native.SetWindowPos(Handle(w), IntPtr.Zero, x, y, width, height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }

        /// DPI scale of the monitor a pixel point is on (1.0 = 96 dpi).
        public static double ScaleAt(Native.POINT pt)
        {
            IntPtr mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
            try
            {
                if (GetDpiForMonitor(mon, 0, out uint dx, out _) == 0) return dx / 96.0;
            }
            catch { }
            return 1.0;
        }

        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, int type, out uint dpiX, out uint dpiY);
    }

    public static class Shell
    {
        public static void Open(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
        }

        public static void Run(string exe, string args)
        {
            try { Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true }); } catch { }
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string source, StringBuilder buf, int cch, IntPtr reserved);

        public static string LoadIndirectString(string s)
        {
            var sb = new StringBuilder(512);
            return SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : null;
        }

        /// Runs a console program hidden and returns its output (or null).
        public static string Capture(string exe, string args, int timeoutMs = 15000)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                };
                using var p = Process.Start(psi);
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(timeoutMs);
                return output;
            }
            catch { return null; }
        }
    }
}
