#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace VoxClick.Windows;

/// <summary>
/// Safe Win32 CoreAudio COM interop for reading and setting the default render
/// endpoint's master volume (0.0..1.0) and mute state. All COM failures and
/// missing-device conditions are caught and converted into safe fallbacks.
/// </summary>
public static class AudioEndpointControl
{
    private const uint ClsCtxAll = 0x17;
    private static readonly Guid IidIAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    private enum EDataFlow
    {
        eRender = 0,
        eCapture = 1,
        eAll = 2,
    }

    private enum ERole
    {
        eConsole = 0,
        eMultimedia = 1,
        eCommunications = 2,
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IntPtr ppDevices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice? ppEndpoint);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice? ppDevice);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(IntPtr pClient);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IntPtr pClient);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(
            ref Guid iid,
            uint dwClsCtx,
            IntPtr pActivationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);

        [PreserveSig]
        int OpenPropertyStore(uint stgmAccess, out IntPtr ppProperties);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);

        [PreserveSig]
        int GetState(out uint pdwState);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig]
        int RegisterControlChangeNotify(IntPtr pNotify);

        [PreserveSig]
        int UnregisterControlChangeNotify(IntPtr pNotify);

        [PreserveSig]
        int GetChannelCount(out uint pnChannelCount);

        [PreserveSig]
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);

        [PreserveSig]
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);

        [PreserveSig]
        int GetMasterVolumeLevel(out float pfLevelDB);

        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float pfLevel);

        [PreserveSig]
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);

        [PreserveSig]
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);

        [PreserveSig]
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);

        [PreserveSig]
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);

        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);

        [PreserveSig]
        int GetVolumeStepInfo(out uint pnStep, out uint pnStepCount);

        [PreserveSig]
        int VolumeStepUp(ref Guid pguidEventContext);

        [PreserveSig]
        int VolumeStepDown(ref Guid pguidEventContext);

        [PreserveSig]
        int QueryHardwareSupport(out uint pdwHardwareSupportMask);

        [PreserveSig]
        int GetVolumeRange(out float pflVolumeMindB, out float pflVolumeMaxdB, out float pflVolumeIncrementdB);
    }

    /// <summary>Reads the default render endpoint's master volume (0.0..1.0), or null if unavailable.</summary>
    public static double? GetMasterVolume()
    {
        return TryGetState(out var volume01, out _) ? volume01 : null;
    }

    /// <summary>Sets the default render endpoint's master volume (clamped to 0.0..1.0).</summary>
    public static bool SetMasterVolume(double level01)
    {
        var clamped = (float)Math.Clamp(level01, 0.0, 1.0);
        return WithEndpointVolume(ep =>
        {
            var ctx = Guid.Empty;
            return ep.SetMasterVolumeLevelScalar(clamped, ref ctx) >= 0;
        }, fallback: false);
    }

    /// <summary>Reads the default render endpoint's mute state, or null if unavailable.</summary>
    public static bool? GetMute()
    {
        return TryGetState(out _, out var muted) ? muted : null;
    }

    /// <summary>Sets the default render endpoint's mute state.</summary>
    public static bool SetMute(bool muted)
    {
        return WithEndpointVolume(ep =>
        {
            var ctx = Guid.Empty;
            return ep.SetMute(muted, ref ctx) >= 0;
        }, fallback: false);
    }

    /// <summary>Reads both master volume (0.0..1.0) and mute state in a single COM activation.</summary>
    public static bool TryGetState(out double volume01, out bool muted)
    {
        var result = WithEndpointVolume(ep =>
        {
            var hrVol = ep.GetMasterVolumeLevelScalar(out var scalar);
            var hrMute = ep.GetMute(out var isMuted);
            if (hrVol < 0 || hrMute < 0)
            {
                return (Ok: false, Volume: 0.0, Muted: false);
            }
            return (Ok: true, Volume: Math.Clamp((double)scalar, 0.0, 1.0), Muted: isMuted);
        }, fallback: (Ok: false, Volume: 0.0, Muted: false));

        volume01 = result.Volume;
        muted = result.Muted;
        return result.Ok;
    }

    private static T WithEndpointVolume<T>(Func<IAudioEndpointVolume, T> action, T fallback)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? endpointObj = null;

        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            var hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out device);
            if (hr < 0 || device == null) return fallback;

            var iid = IidIAudioEndpointVolume;
            hr = device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out endpointObj);
            if (hr < 0 || endpointObj is not IAudioEndpointVolume endpointVolume) return fallback;

            return action(endpointVolume);
        }
        catch
        {
            return fallback;
        }
        finally
        {
            if (endpointObj != null && Marshal.IsComObject(endpointObj))
            {
                try { Marshal.ReleaseComObject(endpointObj); } catch { }
            }
            if (device != null && Marshal.IsComObject(device))
            {
                try { Marshal.ReleaseComObject(device); } catch { }
            }
            if (enumerator != null && Marshal.IsComObject(enumerator))
            {
                try { Marshal.ReleaseComObject(enumerator); } catch { }
            }
        }
    }
}

/// <summary>
/// Temporarily ducks system master volume while voice capture or playback is active,
/// and smoothly restores the prior level when finished.
/// </summary>
public sealed class MusicDuckingService
{
    public const double MinVolumeToDuck = 0.12;
    public const double DuckReductionFraction = 0.55;

    private static readonly MusicDuckingEngine Default = new();

    /// <summary>True while master volume is ducked (including during smooth restore).</summary>
    public static bool IsDucked => Default.IsDucked;

    /// <summary>
    /// Lowers master volume by 55% of current if above 0.12 and not muted,
    /// storing the pre-duck level under a lock.
    /// </summary>
    public static void BeginDuck() => Default.BeginDuck();

    /// <summary>
    /// Smoothly restores the pre-duck master volume if currently ducked, then clears the ducked flag.
    /// </summary>
    public static void EndDuck() => Default.EndDuck();

    internal sealed class MusicDuckingEngine
    {
        private readonly object _gate = new();
        private readonly Func<(bool Ok, double Volume01, bool Muted)> _readState;
        private readonly Func<double, bool> _writeVolume;
        private readonly Action<int> _sleep;
        private readonly int _restoreSteps;
        private readonly int _restoreStepDelayMs;

        private double _preDuckVolume;
        private bool _ducked;

        public MusicDuckingEngine()
            : this(
                () => AudioEndpointControl.TryGetState(out var vol, out var muted)
                    ? (true, vol, muted)
                    : (false, 0.0, false),
                AudioEndpointControl.SetMasterVolume,
                Thread.Sleep,
                restoreSteps: 4,
                restoreStepDelayMs: 20)
        {
        }

        internal MusicDuckingEngine(
            Func<(bool Ok, double Volume01, bool Muted)> readState,
            Func<double, bool> writeVolume,
            Action<int> sleep,
            int restoreSteps = 4,
            int restoreStepDelayMs = 20)
        {
            _readState = readState ?? throw new ArgumentNullException(nameof(readState));
            _writeVolume = writeVolume ?? throw new ArgumentNullException(nameof(writeVolume));
            _sleep = sleep ?? throw new ArgumentNullException(nameof(sleep));
            _restoreSteps = Math.Max(1, restoreSteps);
            _restoreStepDelayMs = Math.Max(0, restoreStepDelayMs);
        }

        public bool IsDucked
        {
            get
            {
                lock (_gate) return _ducked;
            }
        }

        public void BeginDuck()
        {
            lock (_gate)
            {
                if (_ducked) return;

                var state = _readState();
                if (!state.Ok || state.Muted || state.Volume01 <= MinVolumeToDuck)
                {
                    return;
                }

                _preDuckVolume = state.Volume01;
                var duckedVolume = Math.Clamp(state.Volume01 * (1.0 - DuckReductionFraction), 0.0, 1.0);
                if (_writeVolume(duckedVolume))
                {
                    _ducked = true;
                }
            }
        }

        public void EndDuck()
        {
            lock (_gate)
            {
                if (!_ducked) return;

                var target = Math.Clamp(_preDuckVolume, 0.0, 1.0);
                var currentState = _readState();
                var start = currentState.Ok
                    ? currentState.Volume01
                    : Math.Clamp(target * (1.0 - DuckReductionFraction), 0.0, 1.0);

                try
                {
                    for (var step = 1; step <= _restoreSteps; step++)
                    {
                        var t = step / (double)_restoreSteps;
                        var level = start + (target - start) * t;
                        _writeVolume(Math.Clamp(level, 0.0, 1.0));
                        if (step < _restoreSteps && _restoreStepDelayMs > 0)
                        {
                            _sleep(_restoreStepDelayMs);
                        }
                    }
                }
                finally
                {
                    _ducked = false;
                }
            }
        }
    }
}

/// <summary>
/// Polls system volume, mute, and CapsLock state to emit HUD popup notifications
/// on user-initiated changes while ignoring baseline initialization and music ducking.
/// </summary>
public sealed class SystemMonitorService
{
    private const int VkCapital = 0x14;
    private const double VolumeChangeThreshold = 0.02;

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    private readonly Func<bool> _isDucked;
    private readonly Func<(bool Ok, double Volume01, bool Muted)> _readAudio;
    private readonly Func<bool> _readCapsLock;

    private bool _initialized;
    private double _lastVolume;
    private bool _lastMuted;
    private bool _lastCapsLock;

    public SystemMonitorService()
        : this(
            () => MusicDuckingService.IsDucked,
            () => AudioEndpointControl.TryGetState(out var vol, out var muted)
                ? (true, vol, muted)
                : (false, 0.0, false),
            () => (GetKeyState(VkCapital) & 0x0001) != 0)
    {
    }

    internal SystemMonitorService(
        Func<bool> isDucked,
        Func<(bool Ok, double Volume01, bool Muted)> readAudio,
        Func<bool> readCapsLock)
    {
        _isDucked = isDucked ?? throw new ArgumentNullException(nameof(isDucked));
        _readAudio = readAudio ?? throw new ArgumentNullException(nameof(readAudio));
        _readCapsLock = readCapsLock ?? throw new ArgumentNullException(nameof(readCapsLock));
    }

    /// <summary>
    /// Polls current system state once and returns a popup tuple if volume changed by &gt;= 0.02,
    /// mute toggled, or CapsLock toggled. Skips the initial baseline poll and ignores audio
    /// changes while music ducking is active.
    /// </summary>
    public (string Kind, string Title, double? Level01)? PollOnce()
    {
        var audio = _readAudio();
        var capsLock = _readCapsLock();

        if (!_initialized)
        {
            _initialized = true;
            if (audio.Ok)
            {
                _lastVolume = audio.Volume01;
                _lastMuted = audio.Muted;
            }
            _lastCapsLock = capsLock;
            return null;
        }

        if (audio.Ok && !_isDucked())
        {
            if (audio.Muted != _lastMuted)
            {
                _lastMuted = audio.Muted;
                _lastVolume = audio.Volume01;
                return audio.Muted
                    ? ("mute", "Muted", 0.0)
                    : ("volume", $"Volume {(int)Math.Round(audio.Volume01 * 100)}%", audio.Volume01);
            }

            if (Math.Abs(audio.Volume01 - _lastVolume) >= VolumeChangeThreshold)
            {
                _lastVolume = audio.Volume01;
                return ("volume", $"Volume {(int)Math.Round(audio.Volume01 * 100)}%", audio.Volume01);
            }
        }

        if (capsLock != _lastCapsLock)
        {
            _lastCapsLock = capsLock;
            return ("capslock", capsLock ? "Caps Lock On" : "Caps Lock Off", null);
        }

        return null;
    }
}
