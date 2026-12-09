// Audio — output devices, volume, microphone mute and the apps playing sound, through Core Audio.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Perch
{
    internal enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }
    internal enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPERTYKEY { public Guid fmtid; public int pid; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPVARIANT
    {
        public ushort vt, r1, r2, r3;
        public IntPtr p;
        public IntPtr p2;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow flow, int stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow flow, ERole role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out int count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDB, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(int channel, float levelDB, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(int channel, out float levelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        [PreserveSig] int GetVolumeStepInfo(out int step, out int count);
        [PreserveSig] int VolumeStepUp(ref Guid ctx);
        [PreserveSig] int VolumeStepDown(ref Guid ctx);
        [PreserveSig] int QueryHardwareSupport(out int mask);
        [PreserveSig] int GetVolumeRange(out float min, out float max, out float inc);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr guid, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr guid, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        [PreserveSig] int RegisterSessionNotification(IntPtr n);
        [PreserveSig] int UnregisterSessionNotification(IntPtr n);
        [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr n);
        [PreserveSig] int UnregisterDuckNotification(IntPtr n);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid ctx);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid ctx);
        [PreserveSig] int GetGroupingParam(out Guid param);
        [PreserveSig] int SetGroupingParam(ref Guid param, ref Guid ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    /// Undocumented but stable since Windows 7: sets the default audio device.
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(IntPtr a, IntPtr b);
        [PreserveSig] int GetDeviceFormat(IntPtr a, int b, IntPtr c);
        [PreserveSig] int ResetDeviceFormat(IntPtr a);
        [PreserveSig] int SetDeviceFormat(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetProcessingPeriod(IntPtr a, int b, IntPtr c, IntPtr d);
        [PreserveSig] int SetProcessingPeriod(IntPtr a, IntPtr b);
        [PreserveSig] int GetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int SetShareMode(IntPtr a, IntPtr b);
        [PreserveSig] int GetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetPropertyValue(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, ERole role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
    }

    public class AudioDevice { public string Id; public string Name; }
    public class PlayingApp { public int Pid; public string Name; public string Path; }

    public static class Audio
    {
        static readonly Guid CLSID_MMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        static readonly Guid CLSID_PolicyConfig = new Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9");
        static Guid IID_IAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
        static Guid IID_IAudioSessionManager2 = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
        static Guid Empty = Guid.Empty;
        const int CLSCTX_ALL = 23, DEVICE_STATE_ACTIVE = 1;
        static PROPERTYKEY FriendlyName = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);

        static IMMDeviceEnumerator Enumerator()
        {
            var t = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
            return (IMMDeviceEnumerator)Activator.CreateInstance(t);
        }

        static IMMDevice Default(EDataFlow flow)
        {
            try
            {
                var e = Enumerator();
                return e.GetDefaultAudioEndpoint(flow, ERole.eMultimedia, out var d) == 0 ? d : null;
            }
            catch { return null; }
        }

        static string NameOf(IMMDevice d)
        {
            try
            {
                if (d.OpenPropertyStore(0, out var store) != 0) return null;
                var key = FriendlyName;
                if (store.GetValue(ref key, out var pv) != 0) return null;
                string s = pv.vt == 31 ? Marshal.PtrToStringUni(pv.p) : null;   // VT_LPWSTR
                PropVariantClear(ref pv);
                return s;
            }
            catch { return null; }
        }

        static IAudioEndpointVolume VolumeOf(IMMDevice d)
        {
            if (d == null) return null;
            var iid = IID_IAudioEndpointVolume;
            return d.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object o) == 0 ? o as IAudioEndpointVolume : null;
        }

        public static List<AudioDevice> Outputs()
        {
            var list = new List<AudioDevice>();
            try
            {
                var e = Enumerator();
                if (e.EnumAudioEndpoints(EDataFlow.eRender, DEVICE_STATE_ACTIVE, out var col) != 0) return list;
                col.GetCount(out int n);
                for (int i = 0; i < n; i++)
                {
                    if (col.Item(i, out var d) != 0) continue;
                    d.GetId(out string id);
                    list.Add(new AudioDevice { Id = id, Name = NameOf(d) ?? "Audio device" });
                }
            }
            catch { }
            return list;
        }

        public static string DefaultOutputId()
        {
            var d = Default(EDataFlow.eRender);
            if (d == null) return null;
            d.GetId(out string id);
            return id;
        }

        public static void SetDefaultOutput(string id)
        {
            try
            {
                var pc = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_PolicyConfig));
                pc.SetDefaultEndpoint(id, ERole.eConsole);
                pc.SetDefaultEndpoint(id, ERole.eMultimedia);
                pc.SetDefaultEndpoint(id, ERole.eCommunications);
            }
            catch (Exception ex) { Debug.WriteLine(ex); }
        }

        public static (double volume, bool muted, bool ok) OutputVolume()
        {
            try
            {
                var v = VolumeOf(Default(EDataFlow.eRender));
                if (v == null) return (0, false, false);
                v.GetMasterVolumeLevelScalar(out float level);
                v.GetMute(out bool muted);
                return (level, muted, true);
            }
            catch { return (0, false, false); }
        }

        public static void SetOutputVolume(double level)
        {
            try
            {
                var v = VolumeOf(Default(EDataFlow.eRender));
                if (v == null) return;
                v.SetMasterVolumeLevelScalar((float)Math.Max(0, Math.Min(1, level)), ref Empty);
                if (level > 0) v.SetMute(false, ref Empty);
            }
            catch { }
        }

        public static bool MicMuted()
        {
            try
            {
                var v = VolumeOf(Default(EDataFlow.eCapture));
                if (v == null) return false;
                v.GetMute(out bool m);
                return m;
            }
            catch { return false; }
        }

        public static bool HasMic() => Default(EDataFlow.eCapture) != null;

        public static void SetMicMuted(bool mute)
        {
            try { VolumeOf(Default(EDataFlow.eCapture))?.SetMute(mute, ref Empty); } catch { }
        }

        /// Apps that are making sound right now on the default output.
        public static List<PlayingApp> Playing()
        {
            var list = new List<PlayingApp>();
            try
            {
                var d = Default(EDataFlow.eRender);
                if (d == null) return list;
                var iid = IID_IAudioSessionManager2;
                if (d.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object o) != 0) return list;
                var mgr = (IAudioSessionManager2)o;
                if (mgr.GetSessionEnumerator(out var sessions) != 0) return list;
                sessions.GetCount(out int n);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < n; i++)
                {
                    if (sessions.GetSession(i, out var s) != 0 || s == null) continue;
                    s.GetState(out int state);
                    if (state != 1) continue;   // AudioSessionStateActive
                    float peak = 0;
                    if (s is IAudioMeterInformation meter) meter.GetPeakValue(out peak);
                    if (peak <= 0.0001f) continue;
                    s.GetProcessId(out uint pid);
                    if (pid == 0) continue;
                    string path = Native.ProcessPath(pid);
                    string name = null;
                    try { if (path != null) name = FileVersionInfo.GetVersionInfo(path).FileDescription; } catch { }
                    if (string.IsNullOrWhiteSpace(name)) name = path != null ? System.IO.Path.GetFileNameWithoutExtension(path) : "App";
                    if (!seen.Add(name)) continue;
                    list.Add(new PlayingApp { Pid = (int)pid, Name = name.Trim(), Path = path });
                }
            }
            catch { }
            return list;
        }
    }
}
