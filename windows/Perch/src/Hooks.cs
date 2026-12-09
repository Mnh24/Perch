// Hooks — one low-level keyboard hook and one low-level mouse hook shared by every keyboard feature:
// the language-switch tap, the clipboard shortcut, window snapping, Fix Layout, snippets and mouse scroll.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace Perch
{
    public static class Hooks
    {
        /// Tags input we send ourselves, so the hooks ignore it.
        public static readonly IntPtr Marker = new IntPtr(0x50524348);

        static IntPtr kbHook, msHook;
        static Native.LowLevelProc kbProc, msProc;   // kept alive so the GC doesn't collect them

        // Language-switch tap state
        static readonly HashSet<int> down = new HashSet<int>();
        static readonly HashSet<string> peak = new HashSet<string>();
        static bool spoiled;
        static DateTime comboStart;

        public const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C,
            VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2, VK_RCONTROL = 0xA3, VK_LMENU = 0xA4, VK_RMENU = 0xA5,
            VK_CAPITAL = 0x14, VK_BACK = 0x08, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_ESCAPE = 0x1B,
            VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28, VK_DELETE = 0x2E, VK_HOME = 0x24, VK_END = 0x23;

        public static bool Installed => kbHook != IntPtr.Zero;

        public static void Start()
        {
            IntPtr mod = Native.GetModuleHandle(null);
            if (kbHook == IntPtr.Zero)
            {
                kbProc = KeyboardProc;
                kbHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, kbProc, mod, 0);
            }
            if (msHook == IntPtr.Zero)
            {
                msProc = MouseProc;
                msHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, msProc, mod, 0);
            }
        }

        public static void Stop()
        {
            if (kbHook != IntPtr.Zero) Native.UnhookWindowsHookEx(kbHook);
            if (msHook != IntPtr.Zero) Native.UnhookWindowsHookEx(msHook);
            kbHook = msHook = IntPtr.Zero;
        }

        static string ModName(int vk)
        {
            switch (vk)
            {
                case VK_LSHIFT: case VK_RSHIFT: case VK_SHIFT: return "shift";
                case VK_LCONTROL: case VK_RCONTROL: case VK_CONTROL: return "ctrl";
                case VK_LMENU: case VK_RMENU: case VK_MENU: return "alt";
                case VK_LWIN: case VK_RWIN: return "win";
                default: return null;
            }
        }

        public static bool IsDown(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

        /// Modifiers held right now: "ctrl", "alt", "shift", "win".
        public static HashSet<string> Mods()
        {
            var m = new HashSet<string>();
            if (IsDown(VK_CONTROL)) m.Add("ctrl");
            if (IsDown(VK_MENU)) m.Add("alt");
            if (IsDown(VK_SHIFT)) m.Add("shift");
            if (IsDown(VK_LWIN) || IsDown(VK_RWIN)) m.Add("win");
            return m;
        }

        static IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
                    if (k.dwExtraInfo != Marker)
                    {
                        int msg = (int)wParam;
                        bool isDown = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN;
                        int vk = (int)k.vkCode;
                        // AltGr sends a fake left Ctrl (scan code 0x21D) before Right Alt: ignore it.
                        bool fakeCtrl = vk == VK_LCONTROL && (k.scanCode & 0x200) != 0;
                        string mod = fakeCtrl ? null : ModName(vk);
                        if (mod != null) TrackModifier(vk, mod, isDown);
                        else if (!fakeCtrl && isDown)
                        {
                            if (down.Count > 0) spoiled = true;   // a real shortcut, not a tap
                            if (HandleKeyDown(vk, k.scanCode)) return new IntPtr(1);
                        }
                    }
                }
                catch (Exception e) { Debug.WriteLine(e); }
            }
            return Native.CallNextHookEx(kbHook, nCode, wParam, lParam);
        }

        static void TrackModifier(int vk, string mod, bool isDown)
        {
            if (isDown)
            {
                // Forget keys Windows says are no longer held (an up event we never saw).
                down.RemoveWhere(v => v != vk && !IsDown(v));
                if (down.Count == 0) { peak.Clear(); spoiled = false; comboStart = DateTime.UtcNow; }
                down.Add(vk);
                peak.Add(mod);
            }
            else
            {
                down.Remove(vk);
                if (down.Count == 0)
                {
                    var p = Prefs.Current;
                    if (!spoiled && p.Enabled && peak.Count > 0 && (DateTime.UtcNow - comboStart).TotalSeconds < 1.0
                        && ShortcutModes.Matches(p.Mode, peak))
                    {
                        Application.Current?.Dispatcher.BeginInvoke(new Action(Langs.SwitchNext));
                    }
                    peak.Clear();
                    spoiled = false;
                }
            }
        }

        /// Returns true to swallow the key.
        static bool HandleKeyDown(int vk, uint scan)
        {
            var mods = Mods();
            if (ClipHistory.HotKeyMatches(vk, mods))
            {
                MaskModifierRelease(mods);
                Application.Current?.Dispatcher.BeginInvoke(new Action(() => ClipPopup.Toggle()));
                return true;
            }
            if (KeyTools.HandleKey(vk, scan, mods))
            {
                MaskModifierRelease(mods);
                return true;
            }
            return false;
        }

        /// After swallowing Alt+key or Win+key, Windows would treat the Alt or Win release as a lone tap
        /// (opening a menu bar or the Start menu). A harmless unassigned key in between prevents that.
        public static void MaskModifierRelease(HashSet<string> mods)
        {
            if (mods.Contains("alt") || mods.Contains("win")) Typist.Tap(0xE8);
        }

        static IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    int msg = (int)wParam;
                    var m = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                    if (m.dwExtraInfo != Marker)
                    {
                        if (msg == Native.WM_LBUTTONDOWN || msg == Native.WM_RBUTTONDOWN || msg == Native.WM_MBUTTONDOWN || msg == Native.WM_XBUTTONDOWN)
                        {
                            if (down.Count > 0) spoiled = true;
                            KeyTools.ResetTyped();
                        }
                        else if (msg == Native.WM_MOUSEWHEEL || msg == Native.WM_MOUSEHWHEEL)
                        {
                            if (down.Count > 0) spoiled = true;
                            short delta = (short)((m.mouseData >> 16) & 0xFFFF);
                            // Mouse wheels move in whole notches of 120; touchpads send smaller steps and are left alone.
                            if (Prefs.Current.ReverseMouse && delta != 0 && delta % 120 == 0)
                            {
                                Typist.Wheel(-delta, msg == Native.WM_MOUSEHWHEEL);
                                return new IntPtr(1);
                            }
                        }
                    }
                }
                catch (Exception e) { Debug.WriteLine(e); }
            }
            return Native.CallNextHookEx(msHook, nCode, wParam, lParam);
        }
    }

    /// Sends keys and text to the app in front.
    public static class Typist
    {
        static Native.INPUT Key(ushort vk, bool up, bool extended = false)
        {
            uint flags = up ? Native.KEYEVENTF_KEYUP : 0;
            if (extended) flags |= Native.KEYEVENTF_EXTENDEDKEY;
            return new Native.INPUT
            {
                type = Native.INPUT_KEYBOARD,
                U = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = vk, dwFlags = flags, dwExtraInfo = Hooks.Marker } },
            };
        }

        static Native.INPUT Unicode(char c, bool up)
        {
            return new Native.INPUT
            {
                type = Native.INPUT_KEYBOARD,
                U = new Native.InputUnion
                {
                    ki = new Native.KEYBDINPUT { wScan = c, dwFlags = Native.KEYEVENTF_UNICODE | (up ? Native.KEYEVENTF_KEYUP : 0), dwExtraInfo = Hooks.Marker },
                },
            };
        }

        static void Send(List<Native.INPUT> list)
        {
            if (list.Count == 0) return;
            Native.SendInput((uint)list.Count, list.ToArray(), Marshal.SizeOf<Native.INPUT>());
        }

        static bool IsExtended(int vk) => vk == Hooks.VK_LEFT || vk == Hooks.VK_RIGHT || vk == Hooks.VK_UP || vk == Hooks.VK_DOWN
            || vk == Hooks.VK_DELETE || vk == Hooks.VK_HOME || vk == Hooks.VK_END || vk == Hooks.VK_RCONTROL || vk == Hooks.VK_RMENU;

        public static void Tap(int vk)
        {
            Send(new List<Native.INPUT> { Key((ushort)vk, false, IsExtended(vk)), Key((ushort)vk, true, IsExtended(vk)) });
        }

        /// Lets go of any modifier the user is still holding, so a shortcut we send isn't mixed with it.
        public static void ReleaseModifiers()
        {
            var list = new List<Native.INPUT>();
            bool winOrAlt = false;
            foreach (int vk in new[] { Hooks.VK_LCONTROL, Hooks.VK_RCONTROL, Hooks.VK_LMENU, Hooks.VK_RMENU, Hooks.VK_LSHIFT, Hooks.VK_RSHIFT, Hooks.VK_LWIN, Hooks.VK_RWIN })
            {
                if (Hooks.IsDown(vk))
                {
                    if (vk == Hooks.VK_LMENU || vk == Hooks.VK_RMENU || vk == Hooks.VK_LWIN || vk == Hooks.VK_RWIN) winOrAlt = true;
                    list.Add(Key((ushort)vk, true, IsExtended(vk)));
                }
            }
            if (winOrAlt) { list.Insert(0, Key(0xE8, true)); list.Insert(0, Key(0xE8, false)); }
            Send(list);
        }

        /// Ctrl + key, e.g. Chord(0x43) for Ctrl+C.
        public static void Ctrl(int vk)
        {
            ReleaseModifiers();
            Send(new List<Native.INPUT>
            {
                Key((ushort)Hooks.VK_LCONTROL, false), Key((ushort)vk, false), Key((ushort)vk, true), Key((ushort)Hooks.VK_LCONTROL, true),
            });
        }

        public static void Backspace(int n)
        {
            var list = new List<Native.INPUT>();
            for (int i = 0; i < n; i++) { list.Add(Key(Hooks.VK_BACK, false)); list.Add(Key(Hooks.VK_BACK, true)); }
            Send(list);
        }

        public static void Type(string text)
        {
            var list = new List<Native.INPUT>();
            foreach (char c in text.Replace("\r\n", "\n"))
            {
                if (c == '\n') { list.Add(Key(Hooks.VK_RETURN, false)); list.Add(Key(Hooks.VK_RETURN, true)); }
                else { list.Add(Unicode(c, false)); list.Add(Unicode(c, true)); }
            }
            Send(list);
        }

        public static void Wheel(int delta, bool horizontal)
        {
            var i = new Native.INPUT
            {
                type = Native.INPUT_MOUSE,
                U = new Native.InputUnion
                {
                    mi = new Native.MOUSEINPUT
                    {
                        mouseData = unchecked((uint)delta),
                        dwFlags = horizontal ? Native.MOUSEEVENTF_HWHEEL : Native.MOUSEEVENTF_WHEEL,
                        dwExtraInfo = Hooks.Marker,
                    },
                },
            };
            Native.SendInput(1, new[] { i }, Marshal.SizeOf<Native.INPUT>());
        }
    }
}
