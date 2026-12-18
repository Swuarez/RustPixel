using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Management;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using OpenPixel.Core;
using OpenPixel.Rendering;
using Windows.ApplicationModel;
using Windows.Devices.Radios;
using Windows.Graphics.Imaging;
using Windows.Media.Control;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace OpenPixel.Services
{
    // ========================================================================
    // Direct CoreAudio COM Interop (Callbacks, NotificationClient, Meter, Multi-Mic)
    // ========================================================================
    internal static class CoreAudioInterop
    {
        private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
        private static readonly Guid IID_IAudioMeterInformation = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");
        private static readonly Guid IID_IAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
        private static readonly Guid SelfEventContextGuid = new("D3487E2A-91B5-4C94-9022-8F03A864415A");

        private static PROPERTYKEY PKEY_AudioEndpoint_FormFactor = new() { fmtid = new Guid("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), pid = 0 };
        private static PROPERTYKEY PKEY_Device_FriendlyName = new() { fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), pid = 14 };

        private static readonly object AudioLock = new();
        private static IMMDeviceEnumerator _enumerator;
        private static NotificationClient _notifClient;
        private static IAudioEndpointVolume _boundRenderVol;
        private static VolumeCallback _volumeCallback;
        private static IAudioMeterInformation _captureMeter;
        private static IAudioMeterInformation _renderMeter;
        private static GlobalAppState _boundState;
        private static Action _wakeUi;
        private static long _lastRenderSwitchMs = 0;

        public static bool HasActiveVolumeCallback => _volumeCallback != null && _boundRenderVol != null;
        public static bool IsInDeviceSwitchGuard() => (ConfigManager.GetTickMs() - _lastRenderSwitchMs) < 900;

        [StructLayout(LayoutKind.Sequential)]
        public struct PROPERTYKEY { public Guid fmtid; public uint pid; }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT
        {
            public ushort vt;
            public ushort wReserved1;
            public ushort wReserved2;
            public ushort wReserved3;
            public IntPtr p1;
            public IntPtr p2;
        }

        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pvar);

        [StructLayout(LayoutKind.Sequential)]
        private struct AUDIO_VOLUME_NOTIFICATION_DATA
        {
            public Guid guidEventContext;
            [MarshalAs(UnmanagedType.Bool)] public bool bMuted;
            public float fMasterVolume;
            public uint nChannels;
            public float afChannelVolumes0;
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IMMDeviceCollection ppDevices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
            [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient pClient);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient pClient);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint pcDevices);
            [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            [PreserveSig] int GetState(out uint pdwState);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint cProps);
            [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
            [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);
            [PreserveSig] int Commit();
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);
            [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);
            [PreserveSig] int GetChannelCount(out uint pnChannelCount);
            [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
            [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
            [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
            [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolumeCallback
        {
            [PreserveSig] int OnNotify(IntPtr pNotifyData);
        }

        [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMNotificationClient
        {
            [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, uint dwNewState);
            [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
            [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
            [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string pwstrDefaultDeviceId);
            [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PROPERTYKEY key);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float pfPeak);
            [PreserveSig] int GetMeteringChannelCount(out uint pnChannels);
            [PreserveSig] int GetChannelsPeakValues(uint u32ChannelCount, IntPtr afPeakValues);
            [PreserveSig] int QueryHardwareSupport(out uint pdwHardwareSupportMask);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out ISimpleAudioVolume AudioVolume);
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
            [PreserveSig] int RegisterSessionNotification(IntPtr SessionNotification);
            [PreserveSig] int UnregisterSessionNotification(IntPtr SessionNotification);
            [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionID, IntPtr duckNotification);
            [PreserveSig] int UnregisterDuckNotification(IntPtr duckNotification);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int SessionCount);
            [PreserveSig] int GetSession(int SessionCount, out IAudioSessionControl2 Session);
        }

        [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int pRetVal);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            [PreserveSig] int GetGroupingParam(out Guid pRetVal);
            [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
            [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig] int GetProcessId(out uint pRetVal);
            [PreserveSig] int IsSystemSoundsSession();
            [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float fLevel, ref Guid EventContext);
            [PreserveSig] int GetMasterVolume(out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid EventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        [ComVisible(true)]
        private sealed class VolumeCallback : IAudioEndpointVolumeCallback
        {
            public int OnNotify(IntPtr pNotifyData)
            {
                if (pNotifyData == IntPtr.Zero) return 0;
                try
                {
                    var data = Marshal.PtrToStructure<AUDIO_VOLUME_NOTIFICATION_DATA>(pNotifyData);
                    var st = _boundState;
                    if (st == null) return 0;

                    float newVolPct = MathF.Round(Math.Clamp(data.fMasterVolume, 0.0f, 1.0f) * 100.0f);
                    bool muted = data.bMuted;
                    bool selfInitiated = data.guidEventContext == SelfEventContextGuid;
                    bool inSwitchGuard = IsInDeviceSwitchGuard();

                    bool wake = false;
                    lock (st.SyncRoot)
                    {
                        bool changed = MathF.Abs(newVolPct - st.MasterVolume) >= 1.0f || muted != st.MasterOutputMuted;
                        st.MasterVolume = newVolPct;
                        st.MasterOutputMuted = muted;

                        if (!selfInitiated && !inSwitchGuard && st.AudioBaselineInitialized && changed && !st.IslandOpen)
                        {
                            WindowsSystemHooks.ShowVolumeToastLocked(st, newVolPct, muted);
                            wake = true;
                        }
                    }
                    if (wake) _wakeUi?.Invoke();
                }
                catch { }
                return 0;
            }
        }

        [ComVisible(true)]
        private sealed class NotificationClient : IMMNotificationClient
        {
            public int OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState)
            {
                if (dwNewState == 1 /* DEVICE_STATE_ACTIVE */) ReapplyMicMuteIfNeeded();
                return 0;
            }

            public int OnDeviceAdded(string pwstrDeviceId)
            {
                System.Threading.ThreadPool.QueueUserWorkItem(_ => ReapplyMicMuteIfNeeded());
                return 0;
            }

            public int OnDeviceRemoved(string pwstrDeviceId) => 0;

            public int OnDefaultDeviceChanged(int flow, int role, string pwstrDefaultDeviceId)
            {
                // CoreAudio callbacks must NEVER block, acquire AudioLock, or release MMDevice objects inline
                // (doing so deadlocks the UI thread when switching Bluetooth off). Queue async work and return at once.
                var st = _boundState;
                if (st == null) return 0;
                if (flow == 0 && role == 1) // eRender, eMultimedia
                {
                    _lastRenderSwitchMs = ConfigManager.GetTickMs();
                    string devId = pwstrDefaultDeviceId ?? "";
                    System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            lock (st.SyncRoot) st.ActiveAudioRenderDeviceId = devId;
                            RebindRenderCallback();
                            WindowsSystemHooks.SyncSystemAudioState(st, allowPopup: false);
                        }
                        catch { }
                    });
                }
                else if (flow == 1) // eCapture
                {
                    System.Threading.ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try
                        {
                            RebindCaptureMeter();
                            ReapplyMicMuteIfNeeded();
                        }
                        catch { }
                    });
                }
                return 0;
            }

            public int OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key) => 0;

            private static void ReapplyMicMuteIfNeeded()
            {
                var st = _boundState;
                if (st == null) return;
                System.Threading.Tasks.Task.Run(() =>
                {
                    bool muted;
                    lock (st.SyncRoot) muted = st.GlobalMicMuted;
                    if (!muted) return;
                    try { TrySetAllCaptureEndpointsMute(true); } catch { }
                });
            }
        }

        public static void EnsureRegistered(GlobalAppState state, Action wakeUi)
        {
            lock (AudioLock)
            {
                _boundState = state;
                _wakeUi = wakeUi;
                try
                {
                    if (_enumerator == null)
                    {
                        Type t = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
                        if (t != null) _enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(t);
                    }
                    if (_enumerator != null && _notifClient == null)
                    {
                        _notifClient = new NotificationClient();
                        _enumerator.RegisterEndpointNotificationCallback(_notifClient);
                    }
                    RebindRenderCallbackLocked();
                    RebindCaptureMeterLocked();
                }
                catch { }
            }
        }

        public static void Shutdown()
        {
            lock (AudioLock)
            {
                try
                {
                    if (_boundRenderVol != null && _volumeCallback != null)
                        _boundRenderVol.UnregisterControlChangeNotify(_volumeCallback);
                }
                catch { }
                try
                {
                    if (_enumerator != null && _notifClient != null)
                        _enumerator.UnregisterEndpointNotificationCallback(_notifClient);
                }
                catch { }
                if (_boundRenderVol != null) { try { Marshal.ReleaseComObject(_boundRenderVol); } catch { } _boundRenderVol = null; }
                if (_captureMeter != null) { try { Marshal.ReleaseComObject(_captureMeter); } catch { } _captureMeter = null; }
                if (_enumerator != null) { try { Marshal.ReleaseComObject(_enumerator); } catch { } _enumerator = null; }
                _volumeCallback = null;
                _notifClient = null;
            }
        }

        private static void RebindRenderCallback()
        {
            lock (AudioLock) RebindRenderCallbackLocked();
        }

        private static void RebindRenderCallbackLocked()
        {
            try
            {
                if (_boundRenderVol != null && _volumeCallback != null)
                {
                    try { _boundRenderVol.UnregisterControlChangeNotify(_volumeCallback); } catch { }
                    try { Marshal.ReleaseComObject(_boundRenderVol); } catch { }
                    _boundRenderVol = null;
                }
                if (_enumerator == null) return;
                if (_enumerator.GetDefaultAudioEndpoint(0, 1, out IMMDevice dev) == 0 && dev != null)
                {
                    try
                    {
                        Guid iid = IID_IAudioEndpointVolume;
                        if (dev.Activate(ref iid, 23, IntPtr.Zero, out object obj) == 0 && obj is IAudioEndpointVolume epVol)
                        {
                            _volumeCallback ??= new VolumeCallback();
                            if (epVol.RegisterControlChangeNotify(_volumeCallback) == 0)
                                _boundRenderVol = epVol;
                            else
                                Marshal.ReleaseComObject(epVol);
                        }
                        if (_renderMeter != null)
                        {
                            try { Marshal.ReleaseComObject(_renderMeter); } catch { }
                            _renderMeter = null;
                        }
                        Guid meterIid = IID_IAudioMeterInformation;
                        if (dev.Activate(ref meterIid, 23, IntPtr.Zero, out object mObj) == 0 && mObj is IAudioMeterInformation rMeter)
                        {
                            _renderMeter = rMeter;
                        }
                    }
                    finally { Marshal.ReleaseComObject(dev); }
                }
            }
            catch { }
        }

        private static void RebindCaptureMeter()
        {
            lock (AudioLock) RebindCaptureMeterLocked();
        }

        private static void RebindCaptureMeterLocked()
        {
            try
            {
                if (_captureMeter != null)
                {
                    try { Marshal.ReleaseComObject(_captureMeter); } catch { }
                    _captureMeter = null;
                }
                if (_enumerator == null) return;
                if (_enumerator.GetDefaultAudioEndpoint(1, 2, out IMMDevice dev) == 0 && dev != null)
                {
                    try
                    {
                        Guid iid = IID_IAudioMeterInformation;
                        if (dev.Activate(ref iid, 23, IntPtr.Zero, out object obj) == 0 && obj is IAudioMeterInformation meter)
                            _captureMeter = meter;
                    }
                    finally { Marshal.ReleaseComObject(dev); }
                }
            }
            catch { }
        }

        public static float TryGetCapturePeakLevel()
        {
            if (!System.Threading.Monitor.TryEnter(AudioLock)) return 0.0f;
            try
            {
                try
                {
                    if (_captureMeter == null) RebindCaptureMeterLocked();
                    if (_captureMeter != null && _captureMeter.GetPeakValue(out float peak) == 0)
                        return Math.Clamp(peak, 0.0f, 1.0f);
                }
                catch { _captureMeter = null; }
            }
            finally { System.Threading.Monitor.Exit(AudioLock); }
            return 0.0f;
        }

        public static float TryGetRenderPeakLevel()
        {
            if (!System.Threading.Monitor.TryEnter(AudioLock)) return 0.0f;
            try
            {
                try
                {
                    if (_renderMeter == null)
                    {
                        _enumerator ??= GetOrCreateEnumerator();
                        if (_enumerator != null && _enumerator.GetDefaultAudioEndpoint(0, 1, out IMMDevice dev) == 0 && dev != null)
                        {
                            try
                            {
                                Guid meterIid = IID_IAudioMeterInformation;
                                if (dev.Activate(ref meterIid, 23, IntPtr.Zero, out object mObj) == 0 && mObj is IAudioMeterInformation rMeter)
                                    _renderMeter = rMeter;
                            }
                            finally { Marshal.ReleaseComObject(dev); }
                        }
                    }
                    if (_renderMeter != null && _renderMeter.GetPeakValue(out float peak) == 0)
                        return Math.Clamp(peak, 0.0f, 1.0f);
                }
                catch { _renderMeter = null; }
            }
            finally { System.Threading.Monitor.Exit(AudioLock); }
            return 0.0f;
        }

        // Self-test hook: with the audio lock held elsewhere (a rebind in flight), neither the
        // device-change callback nor the UI thread's meter reads may wait for it.
        internal static bool AudioStaysNonBlockingForTest()
        {
            lock (AudioLock)
            {
                var caller = System.Threading.Tasks.Task.Run(() =>
                {
                    var client = new NotificationClient();
                    client.OnDefaultDeviceChanged(0, 1, "");
                    client.OnDefaultDeviceChanged(1, 2, "");
                    TryGetRenderPeakLevel();
                    TryGetCapturePeakLevel();
                });
                return caller.Wait(1000);
            }
        }

        private static IMMDeviceEnumerator GetOrCreateEnumerator()
        {
            if (_enumerator != null) return _enumerator;
            Type t = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
            return t != null ? (IMMDeviceEnumerator)Activator.CreateInstance(t) : null;
        }

        /// <summary>
        /// Checks BOTH default Console (0) and Communications (2) capture endpoints.
        /// Reports muted ONLY when every checked default capture endpoint is muted —
        /// preventing false "Muted" badges when an unused webcam/virtual mic is muted
        /// while the user's active microphone is live.
        /// </summary>
        public static bool TryGetEffectiveMicMuted(out bool muted)
        {
            muted = false;
            try
            {
                var enumerator = GetOrCreateEnumerator();
                if (enumerator == null) return false;

                bool foundAny = false;
                bool anyUnmuted = false;
                int[] roles = { 0, 2 }; // eConsole (Default Device) & eCommunications (Default Comm Device)
                foreach (int role in roles)
                {
                    if (enumerator.GetDefaultAudioEndpoint(1, role, out IMMDevice dev) == 0 && dev != null)
                    {
                        try
                        {
                            Guid iid = IID_IAudioEndpointVolume;
                            if (dev.Activate(ref iid, 23, IntPtr.Zero, out object obj) == 0 && obj is IAudioEndpointVolume epVol)
                            {
                                try
                                {
                                    epVol.GetMute(out bool epMuted);
                                    foundAny = true;
                                    if (!epMuted) anyUnmuted = true;
                                }
                                finally { Marshal.ReleaseComObject(epVol); }
                            }
                        }
                        finally { Marshal.ReleaseComObject(dev); }
                    }
                }
                if (!foundAny) return false;
                muted = !anyUnmuted;
                return true;
            }
            catch { return false; }
        }

        public static bool TryGetDefaultEndpointState(bool isCapture, out string deviceId, out float scalar, out bool muted)
        {
            deviceId = "";
            scalar = 0.5f;
            muted = false;
            try
            {
                var enumerator = GetOrCreateEnumerator();
                if (enumerator == null) return false;

                int flow = isCapture ? 1 : 0; // eCapture = 1, eRender = 0
                int role = isCapture ? 2 : 1; // eCommunications = 2, eMultimedia = 1
                if (enumerator.GetDefaultAudioEndpoint(flow, role, out IMMDevice dev) == 0 && dev != null)
                {
                    try
                    {
                        dev.GetId(out deviceId);
                        Guid iid = IID_IAudioEndpointVolume;
                        if (dev.Activate(ref iid, 23, IntPtr.Zero, out object obj) == 0 && obj is IAudioEndpointVolume epVol)
                        {
                            try
                            {
                                epVol.GetMasterVolumeLevelScalar(out scalar);
                                epVol.GetMute(out muted);
                                return true;
                            }
                            finally { Marshal.ReleaseComObject(epVol); }
                        }
                    }
                    finally { Marshal.ReleaseComObject(dev); }
                }
            }
            catch { }
            return false;
        }

        public static bool TrySetDefaultEndpointVolume(bool isCapture, float scalar01, bool unmuteIfPositive)
        {
            try
            {
                var enumerator = GetOrCreateEnumerator();
                if (enumerator == null) return false;

                int flow = isCapture ? 1 : 0;
                if (enumerator.GetDefaultAudioEndpoint(flow, 1, out IMMDevice dev) == 0 && dev != null)
                {
                    try
                    {
                        Guid iid = IID_IAudioEndpointVolume;
                        if (dev.Activate(ref iid, 23, IntPtr.Zero, out object obj) == 0 && obj is IAudioEndpointVolume epVol)
                        {
                            try
                            {
                                Guid ctx = SelfEventContextGuid;
                                epVol.SetMasterVolumeLevelScalar(Math.Clamp(scalar01, 0.0f, 1.0f), ref ctx);
                                if (unmuteIfPositive) epVol.SetMute(false, ref ctx);
                                return true;
                            }
                            finally { Marshal.ReleaseComObject(epVol); }
                        }
                    }
                    finally { Marshal.ReleaseComObject(dev); }
                }
            }
            catch { }
            return false;
        }

        private static bool IsMixerOrLoopbackEndpoint(IMMDevice dev)
        {
            try
            {
                if (dev.OpenPropertyStore(0 /* STGM_READ */, out IPropertyStore props) == 0 && props != null)
                {
                    try
                    {
                        var pvName = new PROPVARIANT();
                        try
                        {
                            if (props.GetValue(ref PKEY_Device_FriendlyName, out pvName) == 0 && pvName.vt == 31 && pvName.p1 != IntPtr.Zero)
                            {
                                string name = Marshal.PtrToStringUni(pvName.p1) ?? "";
                                if (name.Contains("Stereo Mix", StringComparison.OrdinalIgnoreCase) ||
                                    name.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ||
                                    name.Contains("What U Hear", StringComparison.OrdinalIgnoreCase) ||
                                    name.Contains("Wave Out", StringComparison.OrdinalIgnoreCase))
                                {
                                    return true;
                                }
                            }
                        }
                        finally { PropVariantClear(ref pvName); }

                        var pvForm = new PROPVARIANT();
                        try
                        {
                            if (props.GetValue(ref PKEY_AudioEndpoint_FormFactor, out pvForm) == 0 && pvForm.vt == 19)
                            {
                                uint ff = (uint)pvForm.p1.ToInt64();
                                // DigitalAudioDisplayDevice=9, Spdif=7 — skip non-mic render/loopback capture jacks
                                if (ff == 7 || ff == 9) return true;
                            }
                        }
                        finally { PropVariantClear(ref pvForm); }
                    }
                    finally { Marshal.ReleaseComObject(props); }
                }
            }
            catch { }
            return false;
        }

        public static bool TrySetAllCaptureEndpointsMute(bool mute)
        {
            bool anyOk = false;
            try
            {
                var enumerator = GetOrCreateEnumerator();
                if (enumerator == null) return false;
                Guid ctx = SelfEventContextGuid;

                if (enumerator.EnumAudioEndpoints(1 /* eCapture */, 1 /* DEVICE_STATE_ACTIVE */, out IMMDeviceCollection col) == 0 && col != null)
                {
                    try
                    {
                        if (col.GetCount(out uint count) == 0)
                        {
                            for (uint i = 0; i < count; ++i)
                            {
                                try
                                {
                                    if (col.Item(i, out IMMDevice dev) == 0 && dev != null)
                                    {
                                        try
                                        {
                                            if (IsMixerOrLoopbackEndpoint(dev)) continue;
                                            Guid iid = IID_IAudioEndpointVolume;
                                            if (dev.Activate(ref iid, 23, IntPtr.Zero, out object obj) == 0 && obj is IAudioEndpointVolume epVol)
                                            {
                                                try
                                                {
                                                    if (epVol.SetMute(mute, ref ctx) == 0) anyOk = true;
                                                }
                                                finally { Marshal.ReleaseComObject(epVol); }
                                            }
                                        }
                                        finally { Marshal.ReleaseComObject(dev); }
                                    }
                                }
                                catch (COMException) { }
                                catch { }
                            }
                        }
                    }
                    finally { Marshal.ReleaseComObject(col); }
                }

                // Fallback on default capture roles if collection was empty
                if (!anyOk)
                {
                    for (int role = 0; role <= 2; ++role)
                    {
                        try
                        {
                            if (enumerator.GetDefaultAudioEndpoint(1, role, out IMMDevice dev) == 0 && dev != null)
                            {
                                try
                                {
                                    Guid iid = IID_IAudioEndpointVolume;
                                    if (dev.Activate(ref iid, 23, IntPtr.Zero, out object obj) == 0 && obj is IAudioEndpointVolume epVol)
                                    {
                                        try { if (epVol.SetMute(mute, ref ctx) == 0) anyOk = true; }
                                        finally { Marshal.ReleaseComObject(epVol); }
                                    }
                                }
                                finally { Marshal.ReleaseComObject(dev); }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return anyOk;
        }

        public static bool TrySetDefaultEndpointMute(bool isCapture, bool mute)
        {
            if (isCapture) return TrySetAllCaptureEndpointsMute(mute);
            try
            {
                var enumerator = GetOrCreateEnumerator();
                if (enumerator == null) return false;
                Guid ctx = SelfEventContextGuid;
                bool ok = false;
                for (int role = 0; role <= 2; ++role)
                {
                    if (enumerator.GetDefaultAudioEndpoint(0, role, out IMMDevice dev) == 0 && dev != null)
                    {
                        try
                        {
                            Guid iid = IID_IAudioEndpointVolume;
                            if (dev.Activate(ref iid, 23, IntPtr.Zero, out object obj) == 0 && obj is IAudioEndpointVolume epVol)
                            {
                                try { if (epVol.SetMute(mute, ref ctx) == 0) ok = true; }
                                finally { Marshal.ReleaseComObject(epVol); }
                            }
                        }
                        finally { Marshal.ReleaseComObject(dev); }
                    }
                }
                return ok;
            }
            catch { return false; }
        }

        public static string TryGetActiveCaptureAppName(GlobalAppState state)
        {
            try
            {
                var enumerator = GetOrCreateEnumerator();
                if (enumerator == null) return "";
                string fallbackApp = "";
                string obsFallback = "";
                int[] roles = { 2, 1, 0 }; // eCommunications, eMultimedia, eConsole
                foreach (int role in roles)
                {
                    if (enumerator.GetDefaultAudioEndpoint(1 /* eCapture */, role, out IMMDevice dev) != 0 || dev == null)
                        continue;
                    try
                    {
                        Guid smIid = IID_IAudioSessionManager2;
                        if (dev.Activate(ref smIid, 23, IntPtr.Zero, out object smObj) != 0 || smObj is not IAudioSessionManager2 mgr)
                            continue;
                        try
                        {
                            if (mgr.GetSessionEnumerator(out IAudioSessionEnumerator sEnum) != 0 || sEnum == null)
                                continue;
                            try
                            {
                                sEnum.GetCount(out int count);
                                for (int i = 0; i < count; ++i)
                                {
                                    if (sEnum.GetSession(i, out IAudioSessionControl2 ctrl) != 0 || ctrl == null) continue;
                                    try
                                    {
                                        if (ctrl.GetState(out int st) != 0 || st != 1 /* Active */) continue;
                                        if (ctrl.GetProcessId(out uint pid) != 0 || pid == 0) continue;
                                        if (pid == (uint)Environment.ProcessId) continue;
                                        try
                                        {
                                            using var p = Process.GetProcessById((int)pid);
                                            string pName = p.ProcessName;
                                            if (string.IsNullOrWhiteSpace(pName)) continue;
                                            string exe = pName + ".exe";
                                            if (WindowsSystemHooks.IsSensorAppIgnored(state, exe)) continue;
                                            string friendly = WindowsSystemHooks.FormatFriendlyAppName(pName, (int)pid);
                                            if (WindowsSystemHooks.IsDiscordMicApp(friendly))
                                                return friendly; // Discord always wins over background OBS sessions!
                                            bool isObs = pName.Equals("obs64", StringComparison.OrdinalIgnoreCase) ||
                                                         pName.Equals("obs32", StringComparison.OrdinalIgnoreCase) ||
                                                         friendly.Equals("OBS Studio", StringComparison.OrdinalIgnoreCase);
                                            if (isObs)
                                            {
                                                if (string.IsNullOrEmpty(obsFallback)) obsFallback = friendly;
                                            }
                                            else if (string.IsNullOrEmpty(fallbackApp))
                                            {
                                                fallbackApp = friendly;
                                            }
                                        }
                                        catch { }
                                    }
                                    finally { Marshal.ReleaseComObject(ctrl); }
                                }
                            }
                            finally { Marshal.ReleaseComObject(sEnum); }
                        }
                        finally { Marshal.ReleaseComObject(mgr); }
                    }
                    finally { Marshal.ReleaseComObject(dev); }
                }
                if (state != null && state.Discord.InVoice) return "Discord";
                if (!string.IsNullOrEmpty(fallbackApp)) return fallbackApp;
                return obsFallback;
            }
            catch { }
            return "";
        }

        public static List<AppAudioSession> GetRenderAppAudioSessions()
        {
            var result = new List<AppAudioSession>();
            var seenByProc = new Dictionary<string, AppAudioSession>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var enumerator = GetOrCreateEnumerator();
                if (enumerator == null) return result;
                if (enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out IMMDevice dev) != 0 || dev == null)
                    return result;
                try
                {
                    Guid smIid = IID_IAudioSessionManager2;
                    if (dev.Activate(ref smIid, 23, IntPtr.Zero, out object smObj) != 0 || smObj is not IAudioSessionManager2 mgr)
                        return result;
                    try
                    {
                        if (mgr.GetSessionEnumerator(out IAudioSessionEnumerator sEnum) != 0 || sEnum == null)
                            return result;
                        try
                        {
                            sEnum.GetCount(out int count);
                            for (int i = 0; i < count; ++i)
                            {
                                if (sEnum.GetSession(i, out IAudioSessionControl2 ctrl) != 0 || ctrl == null) continue;
                                try
                                {
                                    if (ctrl.IsSystemSoundsSession() == 0) continue; // S_OK means system sounds
                                    if (ctrl.GetState(out int st) != 0 || st == 2 /* Expired */) continue;
                                    if (ctrl.GetProcessId(out uint pid) != 0 || pid == 0) continue;

                                    string procName = "";
                                    try
                                    {
                                        using var p = Process.GetProcessById((int)pid);
                                        procName = p.ProcessName;
                                    }
                                    catch { continue; }
                                    if (string.IsNullOrWhiteSpace(procName)) continue;

                                    float vol = 1.0f;
                                    bool muted = false;
                                    if (ctrl is ISimpleAudioVolume sav)
                                    {
                                        sav.GetMasterVolume(out vol);
                                        sav.GetMute(out muted);
                                    }

                                    string display = WindowsSystemHooks.FormatFriendlyAppName(procName, (int)pid);
                                    if (seenByProc.TryGetValue(procName, out var existing))
                                    {
                                        // Prefer active session's values if duplicate process has multiple audio streams
                                        if (st == 1)
                                        {
                                            existing.Volume01 = Math.Clamp(vol, 0.0f, 1.0f);
                                            existing.Muted = muted;
                                            existing.DisplayName = display;
                                        }
                                    }
                                    else
                                    {
                                        var item = new AppAudioSession
                                        {
                                            ProcessId = (int)pid,
                                            ProcessName = procName,
                                            DisplayName = display,
                                            Volume01 = Math.Clamp(vol, 0.0f, 1.0f),
                                            Muted = muted
                                        };
                                        seenByProc[procName] = item;
                                        result.Add(item);
                                    }
                                }
                                finally { Marshal.ReleaseComObject(ctrl); }
                            }
                        }
                        finally { Marshal.ReleaseComObject(sEnum); }
                    }
                    finally { Marshal.ReleaseComObject(mgr); }
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
            catch { }
            return result;
        }

        public static void SetAppVolume(int pid, string processName, float volume01)
        {
            float clamped = Math.Clamp(volume01, 0.0f, 1.0f);
            try
            {
                var enumerator = GetOrCreateEnumerator();
                if (enumerator == null) return;
                if (enumerator.GetDefaultAudioEndpoint(0, 1, out IMMDevice dev) != 0 || dev == null) return;
                try
                {
                    Guid smIid = IID_IAudioSessionManager2;
                    if (dev.Activate(ref smIid, 23, IntPtr.Zero, out object smObj) != 0 || smObj is not IAudioSessionManager2 mgr) return;
                    try
                    {
                        if (mgr.GetSessionEnumerator(out IAudioSessionEnumerator sEnum) != 0 || sEnum == null) return;
                        try
                        {
                            Guid ctx = SelfEventContextGuid;
                            sEnum.GetCount(out int count);
                            for (int i = 0; i < count; ++i)
                            {
                                if (sEnum.GetSession(i, out IAudioSessionControl2 ctrl) != 0 || ctrl == null) continue;
                                try
                                {
                                    if (ctrl.GetProcessId(out uint spid) != 0 || spid == 0) continue;
                                    bool match = pid > 0 && (int)spid == pid;
                                    if (!match && !string.IsNullOrEmpty(processName))
                                    {
                                        try
                                        {
                                            using var p = Process.GetProcessById((int)spid);
                                            match = string.Equals(p.ProcessName, processName, StringComparison.OrdinalIgnoreCase);
                                        }
                                        catch { }
                                    }
                                    if (match && ctrl is ISimpleAudioVolume sav)
                                    {
                                        sav.SetMasterVolume(clamped, ref ctx);
                                        if (clamped > 0.01f) sav.SetMute(false, ref ctx);
                                    }
                                }
                                finally { Marshal.ReleaseComObject(ctrl); }
                            }
                        }
                        finally { Marshal.ReleaseComObject(sEnum); }
                    }
                    finally { Marshal.ReleaseComObject(mgr); }
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
            catch { }
        }

        public static bool ToggleAppMute(int pid, string processName)
        {
            bool targetMute = true;
            bool determined = false;
            try
            {
                var enumerator = GetOrCreateEnumerator();
                if (enumerator == null) return false;
                if (enumerator.GetDefaultAudioEndpoint(0, 1, out IMMDevice dev) != 0 || dev == null) return false;
                try
                {
                    Guid smIid = IID_IAudioSessionManager2;
                    if (dev.Activate(ref smIid, 23, IntPtr.Zero, out object smObj) != 0 || smObj is not IAudioSessionManager2 mgr) return false;
                    try
                    {
                        if (mgr.GetSessionEnumerator(out IAudioSessionEnumerator sEnum) != 0 || sEnum == null) return false;
                        try
                        {
                            Guid ctx = SelfEventContextGuid;
                            sEnum.GetCount(out int count);
                            for (int i = 0; i < count; ++i)
                            {
                                if (sEnum.GetSession(i, out IAudioSessionControl2 ctrl) != 0 || ctrl == null) continue;
                                try
                                {
                                    if (ctrl.GetProcessId(out uint spid) != 0 || spid == 0) continue;
                                    bool match = pid > 0 && (int)spid == pid;
                                    if (!match && !string.IsNullOrEmpty(processName))
                                    {
                                        try
                                        {
                                            using var p = Process.GetProcessById((int)spid);
                                            match = string.Equals(p.ProcessName, processName, StringComparison.OrdinalIgnoreCase);
                                        }
                                        catch { }
                                    }
                                    if (match && ctrl is ISimpleAudioVolume sav)
                                    {
                                        if (!determined)
                                        {
                                            sav.GetMute(out bool curMute);
                                            targetMute = !curMute;
                                            determined = true;
                                        }
                                        sav.SetMute(targetMute, ref ctx);
                                    }
                                }
                                finally { Marshal.ReleaseComObject(ctrl); }
                            }
                        }
                        finally { Marshal.ReleaseComObject(sEnum); }
                    }
                    finally { Marshal.ReleaseComObject(mgr); }
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
            catch { }
            return determined && targetMute;
        }
    }

    // ========================================================================
    // Windows Media Foundation H.264 MP4 SinkWriter Interop
    // ========================================================================
    internal static class MediaFoundationInterop
    {
        public const uint MF_VERSION = 0x00020070;

        public static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        public static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        public static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        public static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        public static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
        public static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-feef521167cf");
        public static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        public static readonly Guid MF_MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        public static readonly Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = new("a634a91c-822b-4fb8-9494-4de4b551f39f");
        public static readonly Guid MF_SINK_WRITER_DISABLE_THROTTLING = new("08b845d8-2b74-4afe-9d53-be16d2d5ae4f");

        public static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00AA00389B71");
        public static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00AA00389B71");
        public static readonly Guid MFVideoFormat_RGB32 = new("00000016-0000-0010-8000-00AA00389B71");

        [DllImport("mfplat.dll")] public static extern int MFStartup(uint version, uint dwFlags);
        [DllImport("mfplat.dll")] public static extern int MFShutdown();
        [DllImport("mfplat.dll")] public static extern int MFCreateMediaType(out IMFMediaType ppMFType);
        [DllImport("mfplat.dll")] public static extern int MFCreateAttributes(out IMFAttributes ppMFAttributes, uint cInitialSize);
        [DllImport("mfplat.dll")] public static extern int MFCreateMemoryBuffer(uint cbMaxLength, out IMFMediaBuffer ppBuffer);
        [DllImport("mfplat.dll")] public static extern int MFCreateSample(out IMFSample ppIMFSample);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        public static extern int MFCreateSinkWriterFromURL(string pwszOutputURL, IntPtr pByteStream, IMFAttributes pAttributes, out IMFSinkWriter ppSinkWriter);

        [ComImport, Guid("2CD2D921-C447-44A7-A13C-4ADABFC247E3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFAttributes
        {
            [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr Value, out bool pbResult);
            [PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
            [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
            [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
            [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
            [PreserveSig] int GetString(ref Guid guidKey, StringBuilder pwszValue, uint cchBufSize, out uint pcchLength);
            [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            [PreserveSig] int GetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
            [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int SetItem(ref Guid guidKey, IntPtr Value);
            [PreserveSig] int DeleteItem(ref Guid guidKey);
            [PreserveSig] int DeleteAllItems();
            [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
            [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
            [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
            [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
            [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            [PreserveSig] int SetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize);
            [PreserveSig] int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            [PreserveSig] int LockStore();
            [PreserveSig] int UnlockStore();
            [PreserveSig] int GetCount(out uint pcItems);
            [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            [PreserveSig] int CopyAllItems(IMFAttributes pDest);
        }

        [ComImport, Guid("44AE0FA8-EA31-4109-8D2E-4CAE4997C555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFMediaType
        {
            [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr Value, out bool pbResult);
            [PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
            [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
            [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
            [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
            [PreserveSig] int GetString(ref Guid guidKey, StringBuilder pwszValue, uint cchBufSize, out uint pcchLength);
            [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            [PreserveSig] int GetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
            [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int SetItem(ref Guid guidKey, IntPtr Value);
            [PreserveSig] int DeleteItem(ref Guid guidKey);
            [PreserveSig] int DeleteAllItems();
            [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
            [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
            [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
            [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
            [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            [PreserveSig] int SetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize);
            [PreserveSig] int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            [PreserveSig] int LockStore();
            [PreserveSig] int UnlockStore();
            [PreserveSig] int GetCount(out uint pcItems);
            [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            [PreserveSig] int CopyAllItems(IMFAttributes pDest);

            // IMFMediaType methods
            [PreserveSig] int GetMajorType(out Guid pguidMajorType);
            [PreserveSig] int IsCompressedFormat(out bool pfCompressed);
            [PreserveSig] int IsEqual(IMFMediaType pIMediaType, out uint pdwFlags);
            [PreserveSig] int GetRepresentation(Guid guidRepresentation, out IntPtr ppvRepresentation);
            [PreserveSig] int FreeRepresentation(Guid guidRepresentation, IntPtr pvRepresentation);
        }

        [ComImport, Guid("045FA593-8799-42B8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFMediaBuffer
        {
            [PreserveSig] int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
            [PreserveSig] int Unlock();
            [PreserveSig] int GetCurrentLength(out uint pcbCurrentLength);
            [PreserveSig] int SetCurrentLength(uint cbCurrentLength);
            [PreserveSig] int GetMaxLength(out uint pcbMaxLength);
        }

        [ComImport, Guid("C40A00F2-B93A-4D80-AE8C-5A1C634F58E4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFSample
        {
            [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr Value, out bool pbResult);
            [PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
            [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
            [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
            [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
            [PreserveSig] int GetString(ref Guid guidKey, StringBuilder pwszValue, uint cchBufSize, out uint pcchLength);
            [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            [PreserveSig] int GetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
            [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int SetItem(ref Guid guidKey, IntPtr Value);
            [PreserveSig] int DeleteItem(ref Guid guidKey);
            [PreserveSig] int DeleteAllItems();
            [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
            [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
            [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
            [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
            [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            [PreserveSig] int SetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize);
            [PreserveSig] int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            [PreserveSig] int LockStore();
            [PreserveSig] int UnlockStore();
            [PreserveSig] int GetCount(out uint pcItems);
            [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            [PreserveSig] int CopyAllItems(IMFAttributes pDest);

            // IMFSample methods
            [PreserveSig] int GetSampleFlags(out uint pdwSampleFlags);
            [PreserveSig] int SetSampleFlags(uint dwSampleFlags);
            [PreserveSig] int GetSampleTime(out long phnsSampleTime);
            [PreserveSig] int SetSampleTime(long hnsSampleTime);
            [PreserveSig] int GetSampleDuration(out long phnsSampleDuration);
            [PreserveSig] int SetSampleDuration(long hnsSampleDuration);
            [PreserveSig] int GetBufferCount(out uint pdwBufferCount);
            [PreserveSig] int GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer);
            [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer);
            [PreserveSig] int AddBuffer(IMFMediaBuffer pBuffer);
        }

        [ComImport, Guid("3137F1CD-FE5E-4805-A5D8-FB477448CB3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IMFSinkWriter
        {
            [PreserveSig] int AddStream(IMFMediaType pTargetMediaType, out uint pdwStreamIndex);
            [PreserveSig] int SetInputMediaType(uint dwStreamIndex, IMFMediaType pInputMediaType, IntPtr pEncodingParameters);
            [PreserveSig] int BeginWriting();
            [PreserveSig] int WriteSample(uint dwStreamIndex, IMFSample pSample);
            [PreserveSig] int SendStreamTick(uint dwStreamIndex, long llTimestamp);
            [PreserveSig] int PlaceMarker(int eMarkerType, IntPtr pvContext);
            [PreserveSig] int NotifyEndOfSegment(uint dwStreamIndex);
            [PreserveSig] int Flush(uint dwStreamIndex);
            [PreserveSig] int DoFinalize();
            [PreserveSig] int GetServiceForStream(uint dwStreamIndex, ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
            [PreserveSig] int GetStatistics(uint dwStreamIndex, IntPtr pStats);
        }
    }
}
