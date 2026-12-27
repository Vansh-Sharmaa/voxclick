using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;

namespace VoxClick.Windows;

/// <summary>
/// Unified, true per-pixel-alpha (UpdateLayeredWindow) vector-painted Dynamic Island
/// notch modeled on HeyNixi's clean layout:
/// - Flush/floating pure-black capsule with anti-aliased rounded corners &amp; shadow
/// - Glowing visor capsule (soft radial bloom, cursor-gaze, blinking, outfits, heart eyes)
/// - Open state: segmented mode switcher, live clock, icon toolbar, expressive centerpiece,
///   page dots, now playing controls and recent commands
/// </summary>
internal static class VectorNotchWindow
{
    private const int WmTimer = 0x0113;
    private const int WmSetCursor = 0x0020;
    private const int WmMouseLeave = 0x02A3;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmMouseMove = 0x0200;
    private const int WmEraseBkgnd = 0x0014;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopmost = 0x00000008;
    private const int WsExNoActivate = 0x08000000;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const int SwShowNoActivate = 4;
    private const int SwHide = 0;
    private const int TimerId = 1;
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;
    private const int UlwAlpha = 0x02;
    private const int ShadowPad = 14;
    private const int HtClient = 1;
    private const int IdcHand = 32649;
    private const int IdcSizeAll = 32644;
    private const int MonitorDefaultToNearest = 2;

    private static IntPtr _hwnd;
    private static WndProcDelegate? _wndProc;
    private static Action? _onOpenWorkspace;
    private static Action? _onAskArea;

    // Logical DIP target, spring velocity, & current geometry
    private static double _curW = 104, _curH = 34;
    private static double _velW, _velH;
    private static double _tgtW = 104, _tgtH = 34;
    private static double _scale = 1.0;
    private static double _rippleProgress = 1.0;
    private static double _contentFade = 1.0;
    private static double _segThumb;
    private static double _pageFrac;

    // State
    private static bool _visible;
    private static bool _open;
    private static bool _openedByHover;
    private static long _hoverEnterSinceTick;
    private static long _hoverLeaveSinceTick;
    private static double _lastRenderGazeX;
    private static double _lastRenderGazeY;
    private static bool _forceRender = true;
    private static long _lastTickMs;
    private static int _page; // 0 = VoxClick Actions, 1 = Now Playing / Timer, 2 = Recent
    private static bool _voiceActive;
    private static bool _fullscreenHidden;
    private static HudState _hudState = HudState.Listening;
    private static string _label = "Hello!";
    private static string _body = "";
    private static string _coreMode = "Command";
    private static string _outfit = "None";
    private static bool _musicPlaying;
    private static string _trackTitle = "";
    private static string _musicArtist = "";
    private static Bitmap? _musicArt;
    private static string _musicKey = "";
    private static long _musicPeekUntilTick;
    private static double _level;
    private static double _smoothedLevel;
    private static readonly double[] _bars = new double[11];
    private static double _phase;
    private static double _blinkVal;
    private static long _nextBlinkTick;
    private static double _gazeX;
    private static double _gazeY;
    private static long _helloUntilTick;
    private static long _lingerUntilTick;
    private static int _lingerTotalMs;
    private static double _userOpacity = 0.98;
    private static int _hoverIndex = -1;
    private static int _pressedIndex = -1;
    private static long _heartUntilTick;
    private static double _horizontalOffsetDip;

    // Pointer drag state (horizontal move along the top edge, persisted)
    private static bool _dragging;
    private static bool _dragMoved;
    private static bool _mouseTracked;
    private static int _dragStartScreenX;
    private static double _dragStartOffsetDip;

    // Reusable DIBSection buffer (zero per-frame GDI/bitmap allocation)
    private static IntPtr _memDc;
    private static IntPtr _dibBmp;
    private static IntPtr _dibOldBmp;
    private static IntPtr _dibBits;
    private static Bitmap? _dibGdiPlus;
    private static Graphics? _dibGraphics;
    private static int _dibW, _dibH;
    private static Bitmap? _mascotBitmap;
    private static bool _mascotLoadAttempted;

    // Voice-triggered countdown timer & reminders & history
    private static long _timerEndTick;
    private static long _timerTotalMs;
    private static int _shownTimerSec = -1;
    private static string _timerLabel = "";
    private static readonly List<(long DueMs, string Title)> _reminders = new();
    private static readonly List<string> _history = new();
    private static string _dictationStyle = "Clean";

    // Cached GDI+ text resources (keyed by scale so DPR stays crisp without per-frame fonts)
    private static readonly Dictionary<(float Pt, FontStyle Style, bool Mono, int Scale), Font> FontCache = new();
    private static readonly StringFormat SfLeftCenter = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
    private static readonly StringFormat SfCenterCenter = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
    private static readonly StringFormat SfFarCenter = new() { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
    private static readonly StringFormat SfLeftTopWrap = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisWord };

    private sealed record HitZone(RectangleF Bounds, Action OnClick, int Index);
    private static readonly List<HitZone> _hitZones = new();

    public static bool IsVoiceActive => _voiceActive;

    public static void Initialize(Action onOpenWorkspace, Action? onAskArea = null)
    {
        _onOpenWorkspace = onOpenWorkspace;
        _onAskArea = onAskArea;
        EnsureWindow();
        if (_hwnd == IntPtr.Zero) return;

        var data = NotchTaskStore.Load();
        _coreMode = string.IsNullOrWhiteSpace(data.CoreMode) ? "Command" : data.CoreMode;
        _dictationStyle = string.IsNullOrWhiteSpace(data.DictationStyle) ? "Clean" : data.DictationStyle;
        _outfit = string.IsNullOrWhiteSpace(data.Outfit) ? "None" : data.Outfit;
        _horizontalOffsetDip = data.HorizontalOffsetDip;
        _userOpacity = Math.Clamp(data.OpacityPercent / 100.0, 0.3, 1.0);

        _voiceActive = false;
        _open = false;
        _openedByHover = false;
        _label = "Hello!";
        _body = "";
        _page = 0;
        _pageFrac = 0;
        _segThumb = ModeIndex(_coreMode);
        _heartUntilTick = 0;
        _pressedIndex = -1;
        _hoverIndex = -1;
        _dragging = false;
        _dragMoved = false;
        _tgtW = 178;
        _tgtH = 36;
        _curW = 96;
        _curH = 28;
        _helloUntilTick = Environment.TickCount64 + 2200;
        _nextBlinkTick = Environment.TickCount64 + 2000;
        _lastTickMs = Environment.TickCount64;
        _visible = true;

        ShowWindow(_hwnd, SwShowNoActivate);
        RenderFrame();
    }

    public static void SetMusicState(bool playing, string title, string? artist = null, byte[]? artwork = null)
    {
        var cleanTitle = (title ?? "").Trim();
        var cleanArtist = (artist ?? "").Trim();
        var now = Environment.TickCount64;
        var key = cleanTitle + "\u0001" + cleanArtist;
        if (!string.Equals(key, _musicKey, StringComparison.Ordinal))
        {
            _musicKey = key;
            _musicArt?.Dispose();
            _musicArt = artwork is { Length: > 0 } ? DecodeArtwork(artwork) : null;
        }
        else if (_musicArt == null && artwork is { Length: > 0 })
        {
            _musicArt = DecodeArtwork(artwork);
        }

        var isNewTrack = playing && cleanTitle.Length > 0 &&
                         !string.Equals(cleanTitle, _trackTitle, StringComparison.OrdinalIgnoreCase);
        _musicPlaying = playing;
        _trackTitle = cleanTitle;
        _musicArtist = cleanArtist;
        if (!playing) _musicPeekUntilTick = 0;

        if (isNewTrack && !_voiceActive && !_open && now > _helloUntilTick)
        {
            _musicPeekUntilTick = now + 2600;
        }
        if (!_voiceActive && !_open && now > _helloUntilTick)
        {
            UpdateRestingTarget();
        }
        _forceRender = true;
    }

    public static void SetOutfit(string outfit)
    {
        _outfit = string.IsNullOrWhiteSpace(outfit) ? "None" : outfit;
        _forceRender = true;
    }

    public static void SetOpacityPercent(int percent)
    {
        _userOpacity = Math.Clamp(percent / 100.0, 0.3, 1.0);
        _forceRender = true;
    }

    public static void TriggerHeartEyes()
    {
        _heartUntilTick = Environment.TickCount64 + 2400;
        _rippleProgress = 0.0;
        _forceRender = true;
    }

    public static void SetFullscreenHidden(bool hidden)
    {
        _fullscreenHidden = hidden;
        if (_hwnd == IntPtr.Zero) return;
        if (hidden && !_voiceActive && !_open && !_openedByHover) ShowWindow(_hwnd, SwHide);
        else if (_visible) ShowWindow(_hwnd, SwShowNoActivate);
    }

    public static void ShowVoiceState(HudState state, string? label, string? body, string? modeLabel = null)
    {
        EnsureWindow();
        if (_hwnd == IntPtr.Zero) return;

        _open = false;
        _openedByHover = false;
        _voiceActive = true;
        _hudState = state;
        _label = string.IsNullOrWhiteSpace(label) ? HudPresentation.Spec(state).Label : label.Trim();
        _body = (body ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(modeLabel)) _coreMode = modeLabel.Trim();
        _segThumb = ModeIndex(_coreMode);
        _lingerUntilTick = 0;
        _lingerTotalMs = 0;
        _rippleProgress = 0.0;
        _contentFade = 0.15;
        _helloUntilTick = 0;
        _pressedIndex = -1;
        _hoverIndex = -1;

        if (_body.Length == 0)
        {
            _tgtW = 336;
            _tgtH = 50;
        }
        else
        {
            _tgtW = 540;
            var lines = Math.Clamp(EstimateLines(_body), 1, 6);
            _tgtH = 62 + lines * 21;
        }

        if (state == HudState.Done) { _lingerTotalMs = 1600; _lingerUntilTick = Environment.TickCount64 + _lingerTotalMs; }
        else if (state == HudState.Error) { _lingerTotalMs = 6000; _lingerUntilTick = Environment.TickCount64 + _lingerTotalMs; }

        ShowWindow(_hwnd, SwShowNoActivate);
        _forceRender = true;
    }

    public static void SetLevel(double level) => _level = Math.Clamp(level, 0, 1);

    public static void EndVoiceToResting()
    {
        _voiceActive = false;
        _body = "";
        _lingerUntilTick = 0;
        if (!_open) UpdateRestingTarget();
        _forceRender = true;
    }

    public static void ToggleOpen()
    {
        if (_voiceActive) return;
        _open = !_open;
        _pressedIndex = -1;
        _hoverIndex = -1;
        if (_open)
        {
            _tgtW = 680;
            _tgtH = 212;
            _contentFade = 0.15;
            _rippleProgress = 0.0;
            _helloUntilTick = 0;
            if (_hwnd != IntPtr.Zero) ShowWindow(_hwnd, SwShowNoActivate);
        }
        else
        {
            _openedByHover = false;
            UpdateRestingTarget();
        }
        _forceRender = true;
    }

    internal static bool IsPointInHoverZone(int curX, int curY, int monX, int monY, int monW, double curW, double curH, double scale, bool isOpen, double offsetPx = 0)
    {
        var centerX = monX + monW / 2 + (int)Math.Round(offsetPx);
        var extraW = isOpen ? 52 : 24;
        var pillHalfW = (int)Math.Ceiling((curW * scale) / 2.0) + (int)Math.Ceiling(extraW * scale);
        if (isOpen)
        {
            var openH = (int)Math.Ceiling((curH * scale) + 44 * scale);
            return curX >= centerX - pillHalfW && curX <= centerX + pillHalfW
                   && curY >= monY && curY <= monY + openH;
        }

        var pillH = (int)Math.Ceiling((curH * scale) + 10 * scale);
        var inPill = curX >= centerX - pillHalfW && curX <= centerX + pillHalfW
                     && curY >= monY && curY <= monY + pillH;

        // Top-edge peek strip (like HeyNixi) so sliding the cursor to the top-center bezel pops the notch open
        var edgeHalfW = (int)Math.Ceiling(160 * scale);
        var edgeH = (int)Math.Ceiling(10 * scale);
        var inTopEdge = curX >= centerX - edgeHalfW && curX <= centerX + edgeHalfW
                        && curY >= monY && curY <= monY + edgeH;
        return inPill || inTopEdge;
    }

    internal static bool ShouldRetractFromHover(bool insideNotch, long nowMs, ref long leaveSinceMs, bool pointerPressed, long retractDelayMs = 1150)
    {
        if (insideNotch || pointerPressed)
        {
            leaveSinceMs = 0;
            return false;
        }
        if (leaveSinceMs == 0)
        {
            leaveSinceMs = nowMs;
            return false;
        }
        if (nowMs - leaveSinceMs >= retractDelayMs)
        {
            leaveSinceMs = 0;
            return true;
        }
        return false;
    }

    internal static (double GazeX, double GazeY) ComputeCursorGaze(int curX, int curY, int faceX, int faceY, double scale)
    {
        var dx = curX - faceX;
        var dy = curY - faceY;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 1.0) return (0.0, 0.0);
        var reach = Math.Min(1.0, dist / Math.Max(80.0, 220.0 * scale));
        return ((dx / dist) * reach, (dy / dist) * reach);
    }

    public static void StartCountdown(int seconds, string? label = null)
    {
        if (seconds <= 0) return;
        _timerTotalMs = seconds * 1000L;
        _timerEndTick = Environment.TickCount64 + _timerTotalMs;
        _timerLabel = (label ?? "").Trim();
        _shownTimerSec = -1;
        if (!_voiceActive && !_open) UpdateRestingTarget();
        _forceRender = true;
    }

    public static void AddReminder(DateTimeOffset dueAt, string title)
    {
        var deltaMs = Math.Max(1000L, (long)(dueAt - DateTimeOffset.Now).TotalMilliseconds);
        _reminders.Add((Environment.TickCount64 + deltaMs, title));
    }

    public static void RecordHistory(string text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return;
        _history.RemoveAll(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase));
        _history.Insert(0, t);
        if (_history.Count > 5) _history.RemoveRange(5, _history.Count - 5);
        _forceRender = true;
    }

    private static bool HasMusic => _musicPlaying && !string.IsNullOrWhiteSpace(_trackTitle);
    private static bool HasTrack => !string.IsNullOrWhiteSpace(_trackTitle);

    private static int ModeIndex(string mode)
    {
        if (string.Equals(mode, "Dictate", StringComparison.OrdinalIgnoreCase)) return 1;
        if (string.Equals(mode, "Write", StringComparison.OrdinalIgnoreCase)) return 2;
        return 0;
    }

    private static string FormatClockMs(long remainingMs)
    {
        var totalSec = Math.Max(0, (int)Math.Ceiling(remainingMs / 1000.0));
        return $"{totalSec / 60}:{totalSec % 60:D2}";
    }

    private static int EstimateLines(string text, int charsPerLine = 60)
    {
        var total = 0;
        foreach (var part in (text ?? "").Replace("\r", "").Split('\n'))
        {
            total += Math.Max(1, (int)Math.Ceiling(part.Length / (double)charsPerLine));
        }
        return Math.Max(1, total);
    }

    private static void SetPage(int page)
    {
        _page = Math.Clamp(page, 0, 2);
        _forceRender = true;
    }

    private static void UpdateRestingTarget()
    {
        var now = Environment.TickCount64;
        if (HasMusic)
        {
            var peek = _musicPeekUntilTick > now;
            _label = _trackTitle;
            _tgtW = peek ? 344 : 248;
            _tgtH = peek ? 50 : 38;
        }
        else if (_timerEndTick > now)
        {
            _label = FormatClockMs(_timerEndTick - now);
            _tgtW = 152;
            _tgtH = 36;
        }
        else
        {
            _label = "";
            _tgtW = 104;
            _tgtH = 34;
        }
        _forceRender = true;
    }

    private static void EnsureWindow()
    {
        if (_hwnd != IntPtr.Zero) return;
        _wndProc = WndProc;
        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandle(null),
            lpszClassName = "VoxClickVectorNotchClass",
        };
        RegisterClassEx(ref wc);

        _hwnd = CreateWindowEx(
            WsExLayered | WsExToolWindow | WsExTopmost | WsExNoActivate,
            "VoxClickVectorNotchClass",
            "",
            WsPopup,
            0, 0, 120, 48,
            IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);

        if (_hwnd != IntPtr.Zero)
        {
            try { SetWindowDisplayAffinity(_hwnd, WdaExcludeFromCapture); } catch { }
        }
    }

    public static void TickFromVSync()
    {
        if (_hwnd == IntPtr.Zero || !_visible) return;
        var now = Environment.TickCount64;
        var dt = _lastTickMs == 0 ? 0.016 : Math.Clamp((now - _lastTickMs) / 1000.0, 0.001, 0.05);
        _lastTickMs = now;

        _phase += dt * 8.5;
        _smoothedLevel += (_level - _smoothedLevel) * (1.0 - Math.Exp(-22.0 * dt));

        // Natural blinking every ~2.8 - 5.2 seconds
        if (_nextBlinkTick == 0) _nextBlinkTick = now + 2600;
        if (now >= _nextBlinkTick)
        {
            var elapsedBlink = now - _nextBlinkTick;
            if (elapsedBlink < 140)
            {
                _blinkVal = Math.Sin((elapsedBlink / 140.0) * Math.PI);
            }
            else
            {
                _blinkVal = 0.0;
                _nextBlinkTick = now + 2800 + (now % 2400);
            }
        }
        else
        {
            _blinkVal = 0.0;
        }

        if (!_voiceActive && !_open && _helloUntilTick > 0 && now >= _helloUntilTick)
        {
            _helloUntilTick = 0;
            UpdateRestingTarget();
        }
        if (_musicPeekUntilTick > 0 && now >= _musicPeekUntilTick)
        {
            _musicPeekUntilTick = 0;
            if (!_voiceActive && !_open) UpdateRestingTarget();
        }
        if (_voiceActive && _lingerUntilTick > 0 && now >= _lingerUntilTick)
        {
            EndVoiceToResting();
        }
        if (_timerEndTick > 0)
        {
            if (now >= _timerEndTick)
            {
                _timerEndTick = 0;
                _timerTotalMs = 0;
                _shownTimerSec = -1;
                var msg = string.IsNullOrEmpty(_timerLabel) ? "Timer done!" : $"{_timerLabel} done!";
                ShowVoiceState(HudState.Done, msg, null);
            }
            else if (!_voiceActive && !_open && !_musicPlaying)
            {
                var remSec = (int)Math.Ceiling((_timerEndTick - now) / 1000.0);
                if (remSec != _shownTimerSec)
                {
                    _shownTimerSec = remSec;
                    _label = FormatClockMs(_timerEndTick - now);
                    _forceRender = true;
                }
            }
        }
        for (var r = _reminders.Count - 1; r >= 0; r--)
        {
            if (now >= _reminders[r].DueMs)
            {
                var title = _reminders[r].Title;
                _reminders.RemoveAt(r);
                ShowVoiceState(HudState.Done, "Reminder", title);
            }
        }

        // 2nd-order lightly-damped spring physics for the Dynamic Island morph
        const double stiffness = 290.0;
        const double damping = 26.5;
        var accW = (_tgtW - _curW) * stiffness - _velW * damping;
        var accH = (_tgtH - _curH) * stiffness - _velH * damping;
        _velW += accW * dt;
        _velH += accH * dt;
        _curW = Math.Max(64.0, _curW + _velW * dt);
        _curH = Math.Max(22.0, _curH + _velH * dt);
        if (Math.Abs(_tgtW - _curW) < 0.15 && Math.Abs(_velW) < 0.5) { _curW = _tgtW; _velW = 0; }
        if (Math.Abs(_tgtH - _curH) < 0.15 && Math.Abs(_velH) < 0.5) { _curH = _tgtH; _velH = 0; }

        if (_rippleProgress < 1.0) _rippleProgress = Math.Min(1.0, _rippleProgress + dt * 2.4);
        _contentFade = Math.Min(1.0, _contentFade + dt * 6.5);

        var segTarget = ModeIndex(_coreMode);
        _segThumb += (segTarget - _segThumb) * (1.0 - Math.Exp(-16.0 * dt));
        _pageFrac += (_page - _pageFrac) * (1.0 - Math.Exp(-16.0 * dt));

        var drive = Math.Clamp(_smoothedLevel, 0, 1);
        var mid = (_bars.Length - 1) / 2.0;
        for (var i = 0; i < _bars.Length; i++)
        {
            var centerW = 1.0 - 0.42 * (Math.Abs(i - mid) / mid);
            var targetH = 3.0 + (15.0 * (0.22 + 0.78 * drive) * centerW) *
                          (0.35 + 0.65 * Math.Abs(Math.Sin(_phase * 2.1 + i * 0.85)));
            _bars[i] += (targetH - _bars[i]) * (1.0 - Math.Exp(-24.0 * dt));
        }

        if (GetCursorPos(out var cur))
        {
            var mon = MonitorFromWindow(GetForegroundWindow(), 2);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            int mx = 0, my = 0, mw = GetSystemMetrics(0);
            if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
            {
                mx = mi.rcMonitor.Left;
                my = mi.rcMonitor.Top;
                mw = Math.Max(640, mi.rcMonitor.Right - mi.rcMonitor.Left);
            }

            // Smoothly track cursor with the visor eyes (resting, hover, open, notifications)
            var scaleF = (float)_scale;
            var pillW = (float)(_curW * _scale);
            var pillH = (float)(_curH * _scale);
            var rectX = mx + (mw - pillW) / 2f + (float)(_horizontalOffsetDip * _scale);
            var face = GetAvatarCenter(new RectangleF(rectX, my, pillW, pillH), scaleF);
            var (tgtGx, tgtGy) = ComputeCursorGaze(cur.x, cur.y, (int)Math.Round(face.X), (int)Math.Round(face.Y), _scale);
            var gazeLerp = 1.0 - Math.Exp(-18.0 * dt);
            _gazeX += (tgtGx - _gazeX) * gazeLerp;
            _gazeY += (tgtGy - _gazeY) * gazeLerp;

            if (!_voiceActive && !_fullscreenHidden)
            {
                var pointerDown = (GetAsyncKeyState(0x01) & 0x8000) != 0;
                var insideNotch = IsPointInHoverZone(cur.x, cur.y, mx, my, mw, _curW, _curH, _scale, _open, _horizontalOffsetDip * _scale);

                if (!_open)
                {
                    if (_dragging || pointerDown)
                    {
                        _hoverEnterSinceTick = 0;
                    }
                    else if (insideNotch)
                    {
                        if (_hoverEnterSinceTick == 0) _hoverEnterSinceTick = now;
                        if (now - _hoverEnterSinceTick >= 65)
                        {
                            _helloUntilTick = 0;
                            _openedByHover = true;
                            _hoverEnterSinceTick = 0;
                            _hoverLeaveSinceTick = 0;
                            _forceRender = true;
                            ToggleOpen();
                        }
                    }
                    else
                    {
                        _hoverEnterSinceTick = 0;
                    }
                }
                else if (_openedByHover)
                {
                    if (ShouldRetractFromHover(insideNotch, now, ref _hoverLeaveSinceTick, pointerDown || _dragging))
                    {
                        _openedByHover = false;
                        _forceRender = true;
                        ToggleOpen();
                    }
                }
            }
        }

        var gazeDelta = Math.Abs(_gazeX - _lastRenderGazeX) + Math.Abs(_gazeY - _lastRenderGazeY);
        var isAnimating = _forceRender
                          || Math.Abs(_curW - _tgtW) > 0.05
                          || Math.Abs(_curH - _tgtH) > 0.05
                          || Math.Abs(_velW) > 0.05
                          || Math.Abs(_velH) > 0.05
                          || _rippleProgress < 1.0
                          || _contentFade < 1.0
                          || _blinkVal > 0.001
                          || _voiceActive
                          || _musicPlaying
                          || _open
                          || _heartUntilTick > now
                          || Math.Abs(_segThumb - segTarget) > 0.004
                          || Math.Abs(_pageFrac - _page) > 0.004
                          || gazeDelta > 0.003;

        if (_fullscreenHidden && !_voiceActive && !_open && !_openedByHover && Math.Abs(_curW - _tgtW) < 2.0)
        {
            ShowWindow(_hwnd, SwHide);
        }
        else if (isAnimating)
        {
            _forceRender = false;
            _lastRenderGazeX = _gazeX;
            _lastRenderGazeY = _gazeY;
            RenderFrame();
        }
    }

    private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmEraseBkgnd) return new IntPtr(1);
        if (msg == WmMouseMove)
        {
            var pt = PointFromLParam(lParam);
            UpdateHover(pt);
            if (!_mouseTracked)
            {
                _mouseTracked = true;
                var tme = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = 2, hwndTrack = hWnd };
                TrackMouseEvent(ref tme);
            }
            if (_dragging) UpdateDrag();
            return IntPtr.Zero;
        }
        if (msg == WmMouseLeave)
        {
            _mouseTracked = false;
            if (!_dragging && _hoverIndex != -1)
            {
                _hoverIndex = -1;
                _forceRender = true;
            }
            return IntPtr.Zero;
        }
        if (msg == WmSetCursor)
        {
            if (((int)lParam.ToInt64() & 0xFFFF) == HtClient)
            {
                if (_dragging)
                {
                    SetCursor(LoadCursor(IntPtr.Zero, (IntPtr)IdcSizeAll));
                    return new IntPtr(1);
                }
                if (_hoverIndex >= 0)
                {
                    SetCursor(LoadCursor(IntPtr.Zero, (IntPtr)IdcHand));
                    return new IntPtr(1);
                }
            }
            return DefWindowProc(hWnd, msg, wParam, lParam);
        }
        if (msg == WmLButtonDown)
        {
            if (!_voiceActive)
            {
                var pt = PointFromLParam(lParam);
                UpdateHover(pt);
                _pressedIndex = HitTest(pt);
                _dragging = true;
                _dragMoved = false;
                if (GetCursorPos(out var cp)) _dragStartScreenX = cp.x;
                _dragStartOffsetDip = _horizontalOffsetDip;
                _hoverEnterSinceTick = 0;
                SetCapture(hWnd);
                _forceRender = true;
            }
            return IntPtr.Zero;
        }
        if (msg == WmLButtonUp)
        {
            ReleaseCapture();
            var wasDragging = _dragging;
            var moved = _dragMoved;
            _dragging = false;
            _dragMoved = false;
            _pressedIndex = -1;
            if (!_voiceActive)
            {
                var pt = PointFromLParam(lParam);
                UpdateHover(pt);
                if (wasDragging && moved)
                {
                    SaveHorizontalOffset();
                    _hoverLeaveSinceTick = 0;
                    _forceRender = true;
                    return IntPtr.Zero;
                }
                if (_open)
                {
                    foreach (var z in _hitZones)
                    {
                        if (z.Bounds.Contains(pt))
                        {
                            z.OnClick();
                            _forceRender = true;
                            return IntPtr.Zero;
                        }
                    }
                    _openedByHover = false;
                    ToggleOpen();
                }
                else
                {
                    _openedByHover = false;
                    ToggleOpen();
                }
            }
            _forceRender = true;
            return IntPtr.Zero;
        }
        if (msg == WmTimer && wParam == (IntPtr)TimerId)
        {
            return IntPtr.Zero;
        }
        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private static PointF PointFromLParam(IntPtr lParam)
    {
        var v = lParam.ToInt64();
        return new PointF((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
    }

    private static void UpdateHover(PointF pt)
    {
        var hit = HitTest(pt);
        if (hit != _hoverIndex)
        {
            _hoverIndex = hit;
            _forceRender = true;
        }
    }

    private static int HitTest(PointF pt)
    {
        foreach (var z in _hitZones)
        {
            if (z.Bounds.Contains(pt)) return z.Index;
        }
        return -1;
    }

    private static void UpdateDrag()
    {
        if (!GetCursorPos(out var cp)) return;
        var dx = cp.x - _dragStartScreenX;
        if (!_dragMoved)
        {
            if (Math.Abs(dx) < 6 * _scale) return;
            _dragMoved = true;
        }
        var mon = MonitorFromPoint(new POINT { x = cp.x, y = cp.y }, MonitorDefaultToNearest);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        var monW = Math.Max(640, GetSystemMetrics(0));
        if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
        {
            monW = Math.Max(640, mi.rcMonitor.Right - mi.rcMonitor.Left);
        }
        var maxOffsetDip = Math.Max(0, (monW / Math.Max(0.1, _scale) - _curW) / 2.0 - 16.0);
        var next = Math.Clamp(_dragStartOffsetDip + dx / Math.Max(0.1, _scale), -maxOffsetDip, maxOffsetDip);
        if (Math.Abs(next - _horizontalOffsetDip) > 0.01)
        {
            _horizontalOffsetDip = next;
            _forceRender = true;
        }
    }

    private static void SaveHorizontalOffset()
    {
        var d = NotchTaskStore.Load();
        d.HorizontalOffsetDip = (int)Math.Round(_horizontalOffsetDip);
        NotchTaskStore.Save(d);
    }

    private static void RenderFrame()
    {
        if (_hwnd == IntPtr.Zero) return;
        var dpi = GetDpiForWindow(_hwnd);
        _scale = dpi > 0 ? dpi / 96.0 : 1.0;

        var s = (float)_scale;
        var pillW = (float)(_curW * _scale);
        var pillH = (float)(_curH * _scale);
        var pad = ShadowPad * s;
        var winW = Math.Max(32, (int)Math.Ceiling(pillW + pad * 2));
        var winH = Math.Max(32, (int)Math.Ceiling(pillH + pad * 2));

        var mon = MonitorFromWindow(GetForegroundWindow(), 2);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        int monX = 0, monY = 0, monW = GetSystemMetrics(0);
        if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
        {
            monX = mi.rcMonitor.Left;
            monY = mi.rcMonitor.Top;
            monW = Math.Max(640, mi.rcMonitor.Right - mi.rcMonitor.Left);
        }
        var offsetPx = (int)Math.Round(_horizontalOffsetDip * _scale);
        var winX = monX + (monW - winW) / 2 + offsetPx;
        winX = Math.Clamp(winX, monX - (int)pad, monX + monW - winW + (int)pad);
        var winY = monY - (int)Math.Round(pad); // Flush at top edge!

        _hitZones.Clear();

        if (!EnsureDibBuffer(winW, winH) || _dibGraphics == null) return;
        var g = _dibGraphics;
        g.Clear(Color.Transparent);

        var now = Environment.TickCount64;
        var accent = CurrentAccent();
        var rect = new RectangleF(pad, pad, pillW, pillH);
        var hasBody = _voiceActive && _body.Length > 0 && rect.Height > 54f * s;
        var radius = _open ? 26f * s : (hasBody ? 24f * s : Math.Min(pillH / 2f, 20f * s));

        // Subtle crisp Apple-grade shadow (soft, no heavy multi-layer blur)
        for (var sh = 3; sh >= 1; sh--)
        {
            var spread = sh * 2.4f * s;
            var sRect = new RectangleF(rect.X - spread * 0.5f, rect.Y + 1.2f * s, rect.Width + spread, rect.Height + spread * 0.8f);
            using var sPath = TopFlushNotchPath(sRect, radius + spread * 0.25f);
            using var sBrush = new SolidBrush(Color.FromArgb(10 * (4 - sh), 0, 0, 0));
            g.FillPath(sBrush, sPath);
        }

        // Pure solid pitch-black OLED surface with razor-thin rim
        using var pillPath = TopFlushNotchPath(rect, radius);
        using (var bgBrush = new SolidBrush(Color.FromArgb(255, 0, 0, 0)))
        {
            g.FillPath(bgBrush, pillPath);
        }
        using (var edgePen = new Pen(Color.FromArgb(28, 255, 255, 255), 1.0f * s))
        {
            g.DrawPath(edgePen, pillPath);
        }

        // Soft state-colored aura baked into the lower capsule edge (clipped inside the pill)
        var auraOn = _voiceActive || _open || HasMusic || _heartUntilTick > now || (_timerEndTick > 0 && !_voiceActive);
        if (auraOn)
        {
            var auraSave = g.Save();
            g.SetClip(pillPath, CombineMode.Intersect);
            DrawRadialGlow(g, rect.X + rect.Width / 2f, rect.Bottom + 6f * s, rect.Width * 0.55f, accent, _open ? 18 : 30);
            g.Restore(auraSave);
        }

        // Bottom progress: notification linger OR resting countdown
        var progressSave = g.Save();
        g.SetClip(pillPath, CombineMode.Intersect);
        if (_voiceActive && _lingerUntilTick > 0 && _lingerTotalMs > 0)
        {
            var remFrac = (float)Math.Clamp((_lingerUntilTick - now) / (double)_lingerTotalMs, 0, 1);
            var barColor = _hudState == HudState.Error
                ? Color.FromArgb(215, 255, 69, 58)
                : (_hudState == HudState.NeedsPermission
                    ? Color.FromArgb(215, 255, 159, 10)
                    : Color.FromArgb(215, 48, 209, 88));
            var track = new RectangleF(rect.X + 22f * s, rect.Bottom - 5.5f * s, rect.Width - 44f * s, 2.6f * s);
            FillRounded(g, track, 1.3f * s, Color.FromArgb(26, 255, 255, 255));
            if (remFrac > 0.01f)
            {
                FillRounded(g, new RectangleF(track.X, track.Y, track.Width * remFrac, track.Height), 1.3f * s, barColor);
            }
        }
        else if (!_voiceActive && !_open && !HasMusic && _timerEndTick > now && _timerTotalMs > 0)
        {
            var remFrac = (float)Math.Clamp((_timerEndTick - now) / (double)_timerTotalMs, 0, 1);
            var track = new RectangleF(rect.X + 18f * s, rect.Bottom - 5f * s, rect.Width - 36f * s, 2.4f * s);
            FillRounded(g, track, 1.2f * s, Color.FromArgb(24, 255, 255, 255));
            FillRounded(g, new RectangleF(track.X, track.Y, Math.Max(2f * s, track.Width * remFrac), track.Height), 1.2f * s, Color.FromArgb(220, 56, 189, 248));
        }
        g.Restore(progressSave);

        // Content (clipped to capsule, entering with a gentle settle)
        var contentOffset = (1.0 - EaseOutCubic((float)Math.Clamp(_contentFade, 0, 1))) * 7.0 * s;
        var contentSave = g.Save();
        g.SetClip(pillPath, CombineMode.Intersect);
        if (contentOffset > 0.05f) g.TranslateTransform(0, (float)contentOffset);
        if (_open && !_voiceActive && pillW > 380 * s && pillH > 110 * s)
        {
            DrawOpenNotchContent(g, rect, s);
        }
        else
        {
            DrawCompactOrVoiceContent(g, rect, s);
        }
        g.Restore(contentSave);

        var screenDc = GetDC(IntPtr.Zero);
        try
        {
            var size = new SIZE { cx = winW, cy = winH };
            var srcPt = new POINT { x = 0, y = 0 };
            var dstPt = new POINT { x = winX, y = winY };
            var constAlpha = (byte)Math.Clamp((int)Math.Round(255 * _userOpacity), 76, 255);
            var blend = new BLENDFUNCTION { BlendOp = AcSrcOver, BlendFlags = 0, SourceConstantAlpha = constAlpha, AlphaFormat = AcSrcAlpha };
            UpdateLayeredWindow(_hwnd, screenDc, ref dstPt, ref size, _memDc, ref srcPt, 0, ref blend, UlwAlpha);
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static bool EnsureDibBuffer(int w, int h)
    {
        if (_memDc != IntPtr.Zero && _dibW == w && _dibH == h && _dibGraphics != null) return true;

        _dibGraphics?.Dispose(); _dibGraphics = null;
        _dibGdiPlus?.Dispose(); _dibGdiPlus = null;
        if (_memDc != IntPtr.Zero && _dibOldBmp != IntPtr.Zero) SelectObject(_memDc, _dibOldBmp);
        if (_dibBmp != IntPtr.Zero) { DeleteObject(_dibBmp); _dibBmp = IntPtr.Zero; }
        if (_memDc != IntPtr.Zero) { DeleteDC(_memDc); _memDc = IntPtr.Zero; }

        var screenDc = GetDC(IntPtr.Zero);
        _memDc = CreateCompatibleDC(screenDc);
        var bi = new BITMAPINFO
        {
            biSize = Marshal.SizeOf<BITMAPINFO>(),
            biWidth = w,
            biHeight = -h, // top-down DIB
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0,
        };
        _dibBmp = CreateDIBSection(_memDc, ref bi, 0, out _dibBits, IntPtr.Zero, 0);
        ReleaseDC(IntPtr.Zero, screenDc);
        if (_dibBmp == IntPtr.Zero || _dibBits == IntPtr.Zero) return false;

        _dibOldBmp = SelectObject(_memDc, _dibBmp);
        _dibGdiPlus = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, _dibBits);
        _dibGraphics = Graphics.FromImage(_dibGdiPlus);
        _dibGraphics.SmoothingMode = SmoothingMode.AntiAlias;
        _dibGraphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        _dibGraphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        _dibW = w;
        _dibH = h;
        return true;
    }

    private static void DrawOpenNotchContent(Graphics g, RectangleF rect, float s)
    {
        var now = Environment.TickCount64;
        var accent = CurrentAccent();

        // Top-Left: VoxClick segmented mode pill (Command | Dictate | Write) with sliding thumb
        string[] modes = { "Command", "Dictate", "Write" };
        var segX = rect.X + 18f * s;
        var topY = rect.Y + 12f * s;
        var segW = 228f * s;
        var segH = 30f * s;
        FillRounded(g, new RectangleF(segX, topY, segW, segH), 15f * s, Color.FromArgb(22, 255, 255, 255));
        var activeMode = ModeIndex(_coreMode);
        var chipW = segW / 3f;
        var thumbX = segX + 2f * s + (float)_segThumb * chipW;
        var thumbRect = new RectangleF(thumbX, topY + 2f * s, chipW - 4f * s, segH - 4f * s);
        FillRounded(g, thumbRect, 13f * s, Color.FromArgb(46, 255, 255, 255));
        StrokeRounded(g, thumbRect, 13f * s, Color.FromArgb(44, 255, 255, 255), 1f * s);

        for (var i = 0; i < 3; i++)
        {
            var bRect = new RectangleF(segX + 2f * s + i * chipW + 0f, topY + 2f * s, chipW - 4f * s, segH - 4f * s);
            var hitRect = new RectangleF(segX + i * chipW, topY, chipW, segH);
            if (_hoverIndex == i && i != activeMode)
            {
                FillRounded(g, bRect, 13f * s, Color.FromArgb(18, 255, 255, 255));
            }
            var active = i == activeMode;
            using (var mf = UiFont(9f, active ? FontStyle.Bold : FontStyle.Regular, s))
            using (var mb = new SolidBrush(Color.FromArgb(active ? 252 : 162, 245, 248, 255)))
            {
                g.DrawString(modes[i], mf, mb, bRect, SfCenterCenter);
            }
            var m = modes[i];
            _hitZones.Add(new HitZone(hitRect, () =>
            {
                _coreMode = m;
                var d = NotchTaskStore.Load();
                d.CoreMode = m;
                NotchTaskStore.Save(d);
                _forceRender = true;
            }, i));
        }

        // Top-Right: live clock/date + 4 minimal toolbar icons
        var rightX = rect.Right - 18f * s;
        var iconSz = 28f * s;
        var iconGap = 4f * s;
        var iconY = topY + 1f * s;
        for (var i = 0; i < 4; i++)
        {
            var ix = rightX - (4 - i) * (iconSz + iconGap) + iconGap;
            var iRect = new RectangleF(ix, iconY, iconSz, iconSz);
            var idx = 10 + i;
            if (_hoverIndex == idx || _pressedIndex == idx)
            {
                using var hf = new SolidBrush(Color.FromArgb(_pressedIndex == idx ? 42 : 24, 255, 255, 255));
                g.FillEllipse(hf, iRect);
            }
            DrawToolbarIcon(g, iRect, i, _hoverIndex == idx || _pressedIndex == idx ? 252 : 180, s);
            var captured = i;
            _hitZones.Add(new HitZone(iRect, () =>
            {
                if (captured == 0) SetPage(1);
                else if (captured == 1) SetPage(2);
                else if (captured == 2) { ToggleOpen(); _onOpenWorkspace?.Invoke(); }
                else ToggleOpen();
                _forceRender = true;
            }, idx));
        }

        var clockRight = rightX - 4f * (iconSz + iconGap) + iconGap - 12f * s;
        var clockLeft = clockRight - 134f * s;
        using (var tf = UiFont(10.5f, FontStyle.Bold, s, mono: true))
        using (var tb = new SolidBrush(Color.FromArgb(246, 250, 250, 252)))
        {
            g.DrawString(DateTime.Now.ToString("HH:mm"), tf, tb, new RectangleF(clockLeft, topY + 1f * s, 134f * s, 15f * s), SfFarCenter);
        }
        using (var df = UiFont(8f, FontStyle.Regular, s))
        using (var db = new SolidBrush(Color.FromArgb(150, 170, 178, 194)))
        {
            g.DrawString(DateTime.Now.ToString("ddd d MMM"), df, db, new RectangleF(clockLeft, topY + 16f * s, 134f * s, 14f * s), SfFarCenter);
        }

        // Centerpiece layout
        var cardY = rect.Y + 54f * s;
        var cardH = 116f * s;
        var emblemW = 116f * s;
        var emblemCx = rect.X + 20f * s + emblemW / 2f;
        var emblemCy = cardY + cardH / 2f;
        var textX = rect.X + 148f * s;
        var textW = rect.Right - textX - 22f * s;

        if (_page == 1)
        {
            DrawNowPlayingPage(g, rect, s, now, accent, cardY, emblemCx, emblemCy, textX, textW);
        }
        else if (_page == 2)
        {
            DrawRecentPage(g, s, cardY, emblemCx, emblemCy, textX, textW);
        }
        else
        {
            DrawActionsPage(g, s, now, accent, cardY, emblemCx, emblemCy, textX, textW);
        }

        DrawPageDots(g, rect, s);
    }

    private static void DrawActionsPage(Graphics g, float s, long now, Color accent, float cardY, float emblemCx, float emblemCy, float textX, float textW)
    {
        DrawGlowingPillEyes(g, emblemCx, emblemCy, 2.6f * s);

        var hour = DateTime.Now.Hour;
        var greeting = hour < 12 ? "Good morning" : (hour < 17 ? "Good afternoon" : "Good evening");
        var headline = _timerEndTick > now ? $"Timer  ·  {FormatClockMs(_timerEndTick - now)}" : greeting;

        using (var browFont = UiFont(8f, FontStyle.Bold, s))
        using (var browBrush = new SolidBrush(Color.FromArgb(200, accent.R, accent.G, accent.B)))
        {
            g.DrawString($"{_coreMode.ToUpperInvariant()}  ·  VOXCLICK", browFont, browBrush,
                new RectangleF(textX, cardY + 1f * s, textW, 14f * s), SfLeftCenter);
        }
        using (var hf = UiFont(15f, FontStyle.Bold, s))
        using (var hb = new SolidBrush(Color.FromArgb(250, 252, 255, 255)))
        {
            g.DrawString(headline, hf, hb, new RectangleF(textX, cardY + 17f * s, textW, 28f * s), SfLeftCenter);
        }
        var subtitle = _history.Count > 0
            ? $"Press Ctrl+Space to talk  ·  Last: {_history[0]}"
            : $"Press Ctrl+Space to talk  ·  {_dictationStyle} dictation";
        using (var sf = UiFont(9.2f, FontStyle.Regular, s))
        using (var sb = new SolidBrush(Color.FromArgb(176, 176, 186, 202)))
        {
            g.DrawString(subtitle, sf, sb, new RectangleF(textX, cardY + 45f * s, textW, 18f * s), SfLeftCenter);
        }

        string[] actions = { "Ask Screen", "Open Workspace", _coreMode.Equals("Dictate", StringComparison.OrdinalIgnoreCase) ? $"Style: {_dictationStyle}" : "Recent" };
        float[] btnWidths = { 132f, 144f, 132f };
        var btnH = 34f * s;
        var btnGap = 8f * s;
        var btnY = cardY + 72f * s;
        var btnX = textX;
        for (var a = 0; a < 3; a++)
        {
            var abRect = new RectangleF(btnX, btnY, btnWidths[a] * s, btnH);
            btnX += abRect.Width + btnGap;
            var aIdx = 30 + a;
            var primary = a == 1;
            var hovered = _hoverIndex == aIdx || _pressedIndex == aIdx;
            var pressed = _pressedIndex == aIdx;
            if (primary)
            {
                var fill = pressed ? Color.FromArgb(214, 255, 255, 255) : (hovered ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(240, 250, 250, 252));
                FillRounded(g, abRect, btnH / 2f, fill);
            }
            else
            {
                FillRounded(g, abRect, btnH / 2f, Color.FromArgb(pressed ? 44 : (hovered ? 30 : 14), 255, 255, 255));
                StrokeRounded(g, abRect, btnH / 2f, Color.FromArgb(hovered ? 70 : 34, 255, 255, 255), 1f * s);
            }
            using (var af = UiFont(9f, FontStyle.Bold, s))
            using (var at = new SolidBrush(primary ? Color.FromArgb(255, 12, 14, 18) : Color.FromArgb(246, 248, 252, 255)))
            {
                g.DrawString(actions[a], af, at, abRect, SfCenterCenter);
            }
            var cap = a;
            _hitZones.Add(new HitZone(abRect, () =>
            {
                if (cap == 0)
                {
                    _openedByHover = false;
                    ToggleOpen();
                    if (_onAskArea != null) _onAskArea();
                    else { try { _ = new AreaSnipOverlay((_, _) => { }); } catch { } }
                }
                else if (cap == 1)
                {
                    _openedByHover = false;
                    ToggleOpen();
                    _onOpenWorkspace?.Invoke();
                }
                else if (_coreMode.Equals("Dictate", StringComparison.OrdinalIgnoreCase))
                {
                    _dictationStyle = _dictationStyle == "Clean" ? "Exact" : "Clean";
                    var d = NotchTaskStore.Load();
                    d.DictationStyle = _dictationStyle;
                    NotchTaskStore.Save(d);
                }
                else
                {
                    SetPage(2);
                }
                _forceRender = true;
            }, aIdx));
        }
    }

    private static void DrawNowPlayingPage(Graphics g, RectangleF rect, float s, long now, Color accent, float cardY, float emblemCx, float emblemCy, float textX, float textW)
    {
        _ = rect;
        _ = now;
        if (_musicArt != null)
        {
            var artSize = 90f * s;
            var artRect = new RectangleF(emblemCx - artSize / 2f, emblemCy - artSize / 2f, artSize, artSize);
            DrawRadialGlow(g, emblemCx, emblemCy, 68f * s, Color.FromArgb(255, 48, 209, 88), 40);
            using (var artPath = RoundedRect(artRect, 18f * s))
            {
                var st = g.Save();
                g.SetClip(artPath);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(_musicArt, artRect);
                g.Restore(st);
            }
            StrokeRounded(g, artRect, 18f * s, Color.FromArgb(42, 255, 255, 255), 1f * s);
        }
        else
        {
            DrawGlowingPillEyes(g, emblemCx, emblemCy, 2.6f * s);
        }

        var title = HasTrack ? _trackTitle : "Nothing Playing";
        var subtitle = HasTrack
            ? (string.IsNullOrWhiteSpace(_musicArtist) ? (_musicPlaying ? "Now Playing" : "Paused") : $"{_musicArtist}  ·  {(_musicPlaying ? "Now Playing" : "Paused")}")
            : "Play something in Spotify, YouTube or Media Player";

        using (var hf = UiFont(14.5f, FontStyle.Bold, s))
        using (var hb = new SolidBrush(Color.FromArgb(250, 252, 255, 255)))
        {
            g.DrawString(title, hf, hb, new RectangleF(textX, cardY + 4f * s, textW, 24f * s), SfLeftCenter);
        }
        using (var sf = UiFont(9.2f, FontStyle.Regular, s))
        using (var sb = new SolidBrush(Color.FromArgb(172, 176, 186, 202)))
        {
            g.DrawString(subtitle, sf, sb, new RectangleF(textX, cardY + 28f * s, textW, 18f * s), SfLeftCenter);
        }

        if (_musicPlaying)
        {
            var eqRight = textX + textW - 4f * s;
            var eqCy = cardY + 16f * s;
            for (var i = 0; i < 4; i++)
            {
                var bh = (float)((4.0 + 10.0 * Math.Abs(Math.Sin(_phase * 1.9 + i * 0.9))) * s);
                var bw = 2.4f * s;
                var bx = eqRight - (3 - i) * 5f * s;
                FillRounded(g, new RectangleF(bx, eqCy - bh / 2f, bw, bh), bw / 2f, Color.FromArgb(240, 48, 209, 88));
            }
        }

        var ctrlY = cardY + 64f * s;
        var prevRect = new RectangleF(textX, ctrlY, 36f * s, 36f * s);
        var playRect = new RectangleF(textX + 46f * s, ctrlY - 4f * s, 44f * s, 44f * s);
        var nextRect = new RectangleF(textX + 100f * s, ctrlY, 36f * s, 36f * s);

        DrawRoundControl(g, prevRect, 20 + 0, false, s);
        DrawMediaIcon(g, prevRect, 0, _hoverIndex == 20 ? 255 : 220, s);
        DrawRoundControl(g, nextRect, 20 + 2, false, s);
        DrawMediaIcon(g, nextRect, 2, _hoverIndex == 22 ? 255 : 220, s);
        DrawRoundControl(g, playRect, 20 + 1, true, s);
        DrawMediaIcon(g, playRect, 1, 255, s);

        _hitZones.Add(new HitZone(prevRect, () => { _ = NowPlayingService.PreviousTrackAsync(); _forceRender = true; }, 20));
        _hitZones.Add(new HitZone(playRect, () => { _ = NowPlayingService.TogglePlayPauseAsync(); _forceRender = true; }, 21));
        _hitZones.Add(new HitZone(nextRect, () => { _ = NowPlayingService.NextTrackAsync(); _forceRender = true; }, 22));
    }

    private static void DrawRoundControl(Graphics g, RectangleF bounds, int idx, bool primary, float s)
    {
        var hovered = _hoverIndex == idx || _pressedIndex == idx;
        var pressed = _pressedIndex == idx;
        if (primary)
        {
            FillRounded(g, bounds, bounds.Height / 2f,
                pressed ? Color.FromArgb(214, 255, 255, 255) : (hovered ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(242, 250, 250, 252)));
        }
        else
        {
            FillRounded(g, bounds, bounds.Height / 2f, Color.FromArgb(pressed ? 42 : (hovered ? 30 : 16), 255, 255, 255));
            StrokeRounded(g, bounds, bounds.Height / 2f, Color.FromArgb(hovered ? 64 : 32, 255, 255, 255), 1f * s);
        }
    }

    private static void DrawRecentPage(Graphics g, float s, float cardY, float emblemCx, float emblemCy, float textX, float textW)
    {
        DrawGlowingPillEyes(g, emblemCx, emblemCy, 2.6f * s);

        using (var hf = UiFont(13.5f, FontStyle.Bold, s))
        using (var hb = new SolidBrush(Color.FromArgb(250, 252, 255, 255)))
        {
            g.DrawString("Recent Commands", hf, hb, new RectangleF(textX, cardY + 1f * s, textW, 24f * s), SfLeftCenter);
        }
        using (var sf = UiFont(9.1f, FontStyle.Regular, s))
        using (var sb = new SolidBrush(Color.FromArgb(168, 176, 186, 202)))
        {
            g.DrawString("Quickly reuse what you just said", sf, sb, new RectangleF(textX, cardY + 24f * s, textW, 16f * s), SfLeftCenter);
        }

        if (_history.Count == 0)
        {
            using var ef = UiFont(9.6f, FontStyle.Regular, s);
            using var eb = new SolidBrush(Color.FromArgb(176, 185, 194, 210));
            g.DrawString("No voice commands yet — press Ctrl+Space to start.", ef, eb,
                new RectangleF(textX, cardY + 50f * s, textW, 22f * s), SfLeftCenter);
            return;
        }

        var rowH = 24f * s;
        var rowGap = 2f * s;
        var accent = CurrentAccent();
        for (var h = 0; h < Math.Min(3, _history.Count); h++)
        {
            var row = new RectangleF(textX, cardY + 40f * s + h * (rowH + rowGap), textW, rowH);
            FillRounded(g, row, rowH / 2f, Color.FromArgb(12, 255, 255, 255));
            using (var dot = new SolidBrush(Color.FromArgb(220, accent.R, accent.G, accent.B)))
            {
                var dr = 2.2f * s;
                g.FillEllipse(dot, row.X + 10f * s, row.Y + row.Height / 2f - dr, dr * 2, dr * 2);
            }
            using var rf = UiFont(9.3f, FontStyle.Regular, s);
            using var rb = new SolidBrush(Color.FromArgb(214, 232, 236, 244));
            g.DrawString(_history[h], rf, rb, new RectangleF(row.X + 21f * s, row.Y, row.Width - 30f * s, row.Height), SfLeftCenter);
        }
    }

    private static void DrawPageDots(Graphics g, RectangleF rect, float s)
    {
        var dotY = rect.Bottom - 15f * s;
        var midX = rect.X + rect.Width / 2f;
        var spacing = 16f * s;
        var activeX = midX + ((float)_pageFrac - 1f) * spacing;
        var activeW = 18f * s;
        var activeH = 5.2f * s;

        for (var p = 0; p < 3; p++)
        {
            var cx = midX + (p - 1) * spacing;
            var idx = 40 + p;
            var hovered = _hoverIndex == idx || _pressedIndex == idx;
            var dist = Math.Abs((float)_pageFrac - p);
            var dotAlpha = (int)Math.Clamp(70 + dist * 100 + (hovered ? 70 : 0), 55, 190);
            var dr = (hovered ? 2.9f : 2.4f) * s;
            using (var db = new SolidBrush(Color.FromArgb(dotAlpha, 255, 255, 255)))
            {
                g.FillEllipse(db, cx - dr, dotY - dr, dr * 2, dr * 2);
            }
            var hit = new RectangleF(cx - 11f * s, dotY - 10f * s, 22f * s, 20f * s);
            var page = p;
            _hitZones.Add(new HitZone(hit, () => SetPage(page), idx));
        }
        FillRounded(g, new RectangleF(activeX - activeW / 2f, dotY - activeH / 2f, activeW, activeH), activeH / 2f, Color.FromArgb(242, 252, 253, 255));
    }

    private static void DrawCompactOrVoiceContent(Graphics g, RectangleF rect, float s)
    {
        var now = Environment.TickCount64;
        var accent = CurrentAccent();
        var idle = !_voiceActive && !_open && string.IsNullOrEmpty(_label) && !HasMusic;
        if (idle)
        {
            DrawGlowingPillEyes(g, rect.X + rect.Width / 2f, rect.Y + rect.Height / 2f, 1.0f * s);
            return;
        }

        var headerH = Math.Min(rect.Height, 48f * s);
        var avatarCx = rect.X + 28f * s;
        var avatarCy = rect.Y + headerH / 2f;

        if (_voiceActive)
        {
            DrawGlowingPillEyes(g, avatarCx, avatarCy, 1.0f * s);

            var textX = rect.X + 56f * s;
            var availW = Math.Max(24f, rect.Right - textX - 76f * s);
            using (var font = UiFont(10.5f, FontStyle.Bold, s))
            using (var tb = new SolidBrush(Color.FromArgb(248, 250, 252, 255)))
            {
                g.DrawString(_label, font, tb, new RectangleF(textX, rect.Y, availW, headerH), SfLeftCenter);
            }

            DrawVoiceStatusBadge(g, rect, headerH, s, accent);

            if (!string.IsNullOrEmpty(_body) && rect.Height > 54f * s)
            {
                var bodyTop = rect.Y + headerH + 2f * s;
                using (var divPen = new Pen(Color.FromArgb(24, 255, 255, 255), 1f * s))
                {
                    g.DrawLine(divPen, rect.X + 20f * s, rect.Y + headerH, rect.Right - 20f * s, rect.Y + headerH);
                }
                var bodyRect = new RectangleF(rect.X + 20f * s, bodyTop, rect.Width - 40f * s, rect.Bottom - bodyTop - 12f * s);
                using var bodyFont = UiFont(10f, FontStyle.Regular, s);
                using var bodyBrush = new SolidBrush(Color.FromArgb(232, 232, 238, 246));
                g.DrawString(_body, bodyFont, bodyBrush, bodyRect, SfLeftTopWrap);
            }
            return;
        }

        if (HasMusic)
        {
            DrawMusicCompact(g, rect, s, avatarCx, avatarCy);
            return;
        }

        // Hello / resting timer pill
        DrawGlowingPillEyes(g, avatarCx, avatarCy, 1.0f * s);
        var isTimer = _timerEndTick > now;
        var labelX = rect.X + 54f * s;
        var labelW = Math.Max(24f, rect.Right - labelX - 14f * s);
        using (var font = isTimer ? UiFont(12f, FontStyle.Bold, s, mono: true) : UiFont(10f, FontStyle.Bold, s))
        using (var brush = new SolidBrush(Color.FromArgb(246, 250, 250, 252)))
        {
            var labelRect = new RectangleF(labelX, rect.Y, labelW, rect.Height - (isTimer ? 4f * s : 0f));
            g.DrawString(_label, font, brush, labelRect, SfLeftCenter);
        }
    }

    private static void DrawMusicCompact(Graphics g, RectangleF rect, float s, float avatarCx, float avatarCy)
    {
        var now = Environment.TickCount64;
        var peek = _musicPeekUntilTick > now || rect.Height > 44f * s;
        var hasArt = _musicArt != null;
        float artSize = peek ? 32f * s : 24f * s;
        var artRect = RectangleF.Empty;
        if (hasArt)
        {
            var artCx = rect.X + 12f * s + artSize / 2f;
            var artCy = rect.Y + rect.Height / 2f;
            artRect = new RectangleF(artCx - artSize / 2f, artCy - artSize / 2f, artSize, artSize);
            var artRadius = (peek ? 9f : 7f) * s;
            using (var ap = RoundedRect(artRect, artRadius))
            {
                var st = g.Save();
                g.SetClip(ap);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(_musicArt!, artRect);
                g.Restore(st);
            }
            StrokeRounded(g, artRect, artRadius, Color.FromArgb(34, 255, 255, 255), 1f * s);
        }
        else
        {
            DrawGlowingPillEyes(g, avatarCx, avatarCy, 1.0f * s);
        }

        var textX = hasArt ? artRect.Right + 10f * s : rect.X + 54f * s;
        var eqReserve = 58f * s;
        var textW = Math.Max(20f, rect.Right - textX - eqReserve);
        if (peek)
        {
            using (var tf = UiFont(9.8f, FontStyle.Bold, s))
            using (var tb = new SolidBrush(Color.FromArgb(248, 250, 252, 255)))
            {
                g.DrawString(_trackTitle, tf, tb, new RectangleF(textX, rect.Y + 7f * s, textW, 18f * s), SfLeftCenter);
            }
            using (var af = UiFont(8.2f, FontStyle.Regular, s))
            using (var ab = new SolidBrush(Color.FromArgb(164, 170, 178, 196)))
            {
                g.DrawString(string.IsNullOrWhiteSpace(_musicArtist) ? "Now Playing" : _musicArtist, af, ab,
                    new RectangleF(textX, rect.Y + 25f * s, textW, 15f * s), SfLeftCenter);
            }
        }
        else
        {
            using (var tf = UiFont(9.8f, FontStyle.Bold, s))
            using (var tb = new SolidBrush(Color.FromArgb(248, 250, 252, 255)))
            {
                g.DrawString(_trackTitle, tf, tb, new RectangleF(textX, rect.Y, textW, rect.Height), SfLeftCenter);
            }
        }

        var eqCx = rect.Right - 16f * s;
        var eqCy = rect.Y + rect.Height / 2f;
        for (var i = 0; i < 4; i++)
        {
            var bh = (float)((4.0 + 10.0 * Math.Abs(Math.Sin(_phase * 1.9 + i * 0.9))) * s);
            var bw = 2.4f * s;
            var bx = eqCx - (3 - i) * 5f * s;
            FillRounded(g, new RectangleF(bx, eqCy - bh / 2f, bw, bh), bw / 2f, Color.FromArgb(245, 48, 209, 88));
        }
    }

    private static void DrawVoiceStatusBadge(Graphics g, RectangleF rect, float headerH, float s, Color accent)
    {
        var cy = rect.Y + headerH / 2f;
        var right = rect.Right - 18f * s;
        if (_hudState == HudState.Listening)
        {
            var bars = _bars.Length;
            var barW = 2.3f * s;
            var gap = 4.2f * s;
            var totalW = (bars - 1) * gap + barW;
            var startX = right - totalW;
            var maxH = 18f * s;
            for (var i = 0; i < bars; i++)
            {
                var bh = (float)Math.Clamp(_bars[i] * s, 2.4f * s, maxH);
                var bx = startX + i * gap;
                var alpha = (int)Math.Clamp(150 + (bh / maxH) * 105, 140, 255);
                FillRounded(g, new RectangleF(bx, cy - bh / 2f, barW, bh), barW / 2f, Color.FromArgb(alpha, 248, 250, 255));
            }
            return;
        }
        if (_hudState is HudState.Thinking or HudState.Acting)
        {
            for (var i = 0; i < 3; i++)
            {
                var wave = (float)Math.Sin(_phase * 1.7 + i * 0.85);
                var alpha = (int)Math.Clamp(150 + 95 * wave, 70, 250);
                var r = 2.5f * s;
                var cx = right - 5f * s - (2 - i) * 7.5f * s;
                var dy = wave * 2.4f * s;
                using var db = new SolidBrush(Color.FromArgb(alpha, 226, 214, 255));
                g.FillEllipse(db, cx - r, cy - r + dy, r * 2, r * 2);
            }
            return;
        }
        if (_hudState == HudState.Done)
        {
            var cx = right - 10f * s;
            var r = 9.5f * s;
            using (var fill = new SolidBrush(Color.FromArgb(46, accent.R, accent.G, accent.B)))
            {
                g.FillEllipse(fill, cx - r, cy - r, r * 2, r * 2);
            }
            using var pen = new Pen(Color.FromArgb(240, accent.R, accent.G, accent.B), 1.5f * s)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
            g.DrawLines(pen, new[]
            {
                new PointF(cx - r * 0.42f, cy + r * 0.02f),
                new PointF(cx - r * 0.10f, cy + r * 0.34f),
                new PointF(cx + r * 0.46f, cy - r * 0.30f),
            });
            return;
        }
        if (_hudState is HudState.Error or HudState.NeedsPermission)
        {
            var pulse = 0.76f + 0.24f * (float)Math.Sin(_phase * 3.0);
            var cx = right - 10f * s;
            var r = 9.5f * s;
            using (var fill = new SolidBrush(Color.FromArgb((int)(44 * pulse), accent.R, accent.G, accent.B)))
            {
                g.FillEllipse(fill, cx - r, cy - r, r * 2, r * 2);
            }
            using var pen = new Pen(Color.FromArgb((int)(240 * pulse), accent.R, accent.G, accent.B), 1.5f * s)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
            };
            g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
            if (_hudState == HudState.Error)
            {
                var q = r * 0.36f;
                g.DrawLine(pen, cx - q, cy - q, cx + q, cy + q);
                g.DrawLine(pen, cx + q, cy - q, cx - q, cy + q);
            }
            else
            {
                g.DrawLine(pen, cx, cy - r * 0.45f, cx, cy + r * 0.10f);
                g.DrawLine(pen, cx, cy + r * 0.45f, cx, cy + r * 0.47f);
            }
            return;
        }
        if (_hudState == HudState.Answer)
        {
            var cx = right - 8f * s;
            var r = 3.2f * s;
            using var db = new SolidBrush(Color.FromArgb(230, accent.R, accent.G, accent.B));
            g.FillEllipse(db, cx - r, cy - r, r * 2, r * 2);
            return;
        }
        for (var i = 0; i < 3; i++)
        {
            var r = 2.3f * s;
            var cx = right - 4f * s - (2 - i) * 6.5f * s;
            using var db = new SolidBrush(Color.FromArgb(190, 240, 245, 255));
            g.FillEllipse(db, cx - r, cy - r, r * 2, r * 2);
        }
    }

    private static Bitmap? GetMascotBitmap()
    {
        if (_mascotLoadAttempted) return _mascotBitmap;
        _mascotLoadAttempted = true;
        try
        {
            var baseDir = AppContext.BaseDirectory;
            string[] candidates =
            {
                System.IO.Path.Combine(baseDir, "Assets", "voxi-mascot.png"),
                System.IO.Path.Combine(baseDir, "voxi-mascot.png"),
                System.IO.Path.Combine(Environment.CurrentDirectory, "clients", "windows-gui", "Assets", "voxi-mascot.png"),
            };
            foreach (var p in candidates)
            {
                if (System.IO.File.Exists(p))
                {
                    _mascotBitmap = new Bitmap(p);
                    break;
                }
            }
        }
        catch { }
        return _mascotBitmap;
    }

    private static Bitmap? DecodeArtwork(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            using var img = Image.FromStream(ms);
            return new Bitmap(img);
        }
        catch
        {
            return null;
        }
    }

    private static Color CurrentAccent()
    {
        if (_voiceActive)
        {
            return _hudState switch
            {
                HudState.Done => Color.FromArgb(255, 48, 209, 88),
                HudState.Error => Color.FromArgb(255, 255, 69, 58),
                HudState.NeedsPermission => Color.FromArgb(255, 255, 159, 10),
                HudState.Thinking or HudState.Acting => Color.FromArgb(255, 168, 85, 247),
                _ => Color.FromArgb(255, 56, 189, 248),
            };
        }
        if (_heartUntilTick > Environment.TickCount64) return Color.FromArgb(255, 255, 92, 138);
        if (_musicPlaying) return Color.FromArgb(255, 48, 209, 88);
        return Color.FromArgb(255, 56, 189, 248);
    }

    private static void DrawGlowingPillEyes(Graphics g, float cx, float cy, float s)
    {
        var now = Environment.TickCount64;
        var drive = (float)_smoothedLevel;
        var accent = CurrentAccent();
        var heart = _heartUntilTick > now;
        var isError = _voiceActive && _hudState == HudState.Error;
        var isDone = _voiceActive && _hudState == HudState.Done;
        var isWorking = _voiceActive && _hudState is HudState.Thinking or HudState.Acting;
        var isListening = _voiceActive && _hudState == HudState.Listening;
        var activeLook = isDone || isError || isWorking || isListening || heart;
        var avatarR = 13.5f * s;

        // Soft radial bloom behind the visor (caller clips to capsule)
        DrawRadialGlow(g, cx, cy, avatarR * 2.15f, accent, activeLook ? 92 : 55);

        // Expanding sonic ripple on state change / hover pop
        if (_rippleProgress < 1.0)
        {
            var rr = avatarR * (0.92f + (float)_rippleProgress * 1.05f);
            var ra = (int)((1.0 - _rippleProgress) * 170);
            if (ra > 4)
            {
                using var rp = new Pen(Color.FromArgb(ra, accent.R, accent.G, accent.B), 1.35f * s);
                g.DrawEllipse(rp, cx - rr, cy - rr, rr * 2, rr * 2);
            }
        }

        // Subtle bob while listening or playing music
        var bobY = isListening
            ? -drive * 1.6f * s
            : (HasMusic ? (float)(Math.Sin(_phase * 1.8) * 0.9f * s) : 0f);
        var fy = cy + bobY;

        var mascot = GetMascotBitmap();
        if (mascot != null)
        {
            var breathe = 1f + (isListening ? (float)(drive * 0.025) : 0f) + (float)(Math.Sin(_phase * 0.9) * 0.006);
            var imgSize = avatarR * 2.34f * breathe;
            var imgRect = new RectangleF(cx - imgSize / 2f, fy - imgSize / 2f + 0.4f * s, imgSize, imgSize);

            var clipState = g.Save();
            using (var clipPath = new GraphicsPath())
            {
                clipPath.AddEllipse(cx - avatarR, fy - avatarR, avatarR * 2f, avatarR * 2f);
                g.SetClip(clipPath);

                var headState = g.Save();
                g.TranslateTransform(cx, fy);
                g.RotateTransform((float)(_gazeX * 5.0) + (HasMusic ? (float)(Math.Sin(_phase * 1.4) * 1.8) : 0f));
                g.ScaleTransform((float)(1.0 - Math.Abs(_gazeX) * 0.05), (float)(1.0 - Math.Abs(_gazeY) * 0.04));
                g.TranslateTransform(-cx, -fy);

                var prevInterp = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(mascot, imgRect);
                g.InterpolationMode = prevInterp;

                var leftEx = imgRect.X + imgRect.Width * 0.39f;
                var rightEx = imgRect.X + imgRect.Width * 0.61f;
                var imgEyeY = imgRect.Y + imgRect.Height * 0.515f;
                var eyeR = avatarR * 0.19f;

                if (heart)
                {
                    var hx = (float)(_gazeX * avatarR * 0.08);
                    DrawHeart(g, leftEx + hx, imgEyeY, eyeR * 1.2f, Color.FromArgb(255, 255, 86, 132));
                    DrawHeart(g, rightEx + hx, imgEyeY, eyeR * 1.2f, Color.FromArgb(255, 255, 86, 132));
                }
                else if (isDone)
                {
                    using var lidBrush = new SolidBrush(Color.FromArgb(242, 255, 234, 224));
                    g.FillEllipse(lidBrush, leftEx - eyeR * 1.15f, imgEyeY - eyeR * 0.62f, eyeR * 2.3f, eyeR * 1.3f);
                    g.FillEllipse(lidBrush, rightEx - eyeR * 1.15f, imgEyeY - eyeR * 0.62f, eyeR * 2.3f, eyeR * 1.3f);
                    using var happyPen = new Pen(Color.FromArgb(255, 32, 28, 60), 1.35f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    g.DrawArc(happyPen, leftEx - eyeR * 1.25f, imgEyeY - eyeR * 0.55f, eyeR * 2.5f, eyeR * 1.8f, 200, 140);
                    g.DrawArc(happyPen, rightEx - eyeR * 1.25f, imgEyeY - eyeR * 0.55f, eyeR * 2.5f, eyeR * 1.8f, 200, 140);
                }
                else if (_blinkVal > 0.40)
                {
                    using var lidBrush = new SolidBrush(Color.FromArgb(242, 255, 232, 222));
                    using var lashPen = new Pen(Color.FromArgb(255, 32, 28, 60), 1.25f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    for (var side = 0; side < 2; side++)
                    {
                        var ex = side == 0 ? leftEx : rightEx;
                        g.FillEllipse(lidBrush, ex - eyeR * 1.05f, imgEyeY - eyeR * 0.55f, eyeR * 2.1f, eyeR * 1.15f);
                        g.DrawArc(lashPen, ex - eyeR * 1.0f, imgEyeY - eyeR * 0.2f, eyeR * 2.0f, eyeR * 0.95f, 195, 150);
                    }
                }
                else
                {
                    var gx = (float)(_gazeX * avatarR * 0.13);
                    var gy = (float)(_gazeY * avatarR * 0.11);
                    using var sparkBrush = new SolidBrush(Color.FromArgb(225, 255, 255, 255));
                    for (var side = 0; side < 2; side++)
                    {
                        var ex = side == 0 ? leftEx : rightEx;
                        g.FillEllipse(sparkBrush, ex + gx - eyeR * 0.25f, imgEyeY + gy - eyeR * 0.30f, eyeR * 0.50f, eyeR * 0.50f);
                    }
                    if (isError)
                    {
                        using var browPen = new Pen(Color.FromArgb(214, 42, 36, 82), 1.25f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                        g.DrawLine(browPen, leftEx - eyeR * 1.4f, imgEyeY - eyeR * 1.55f, leftEx + eyeR * 0.8f, imgEyeY - eyeR * 2.05f);
                        g.DrawLine(browPen, rightEx + eyeR * 1.4f, imgEyeY - eyeR * 1.55f, rightEx - eyeR * 0.8f, imgEyeY - eyeR * 2.05f);
                    }
                }
                g.Restore(headState);
            }
            g.Restore(clipState);
        }
        else
        {
            DrawVectorFallbackFace(g, cx, fy, s, accent, drive, heart, isDone, isError, isListening);
        }

        DrawOutfit(g, cx, fy, avatarR, s);

        var isStatusRing = activeLook || (_voiceActive && _hudState == HudState.NeedsPermission);
        var ringColor = heart
            ? Color.FromArgb(205, 255, 92, 138)
            : isStatusRing ? Color.FromArgb(190, accent.R, accent.G, accent.B) : Color.FromArgb(30, 255, 255, 255);
        using var ringPen = new Pen(ringColor, 1.15f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (isWorking)
        {
            var startDeg = (float)((_phase * 42.0) % 360.0);
            g.DrawArc(ringPen, cx - avatarR, fy - avatarR, avatarR * 2f, avatarR * 2f, startDeg, 230f);
        }
        else
        {
            g.DrawEllipse(ringPen, cx - avatarR, fy - avatarR, avatarR * 2f, avatarR * 2f);
        }
    }

    private static void DrawVectorFallbackFace(Graphics g, float cx, float fy, float s, Color accent, float drive, bool heart, bool isDone, bool isError, bool isListening)
    {
        // 1. Hair back & cute cyber-cat ears
        using (var hairBrush = new SolidBrush(Color.FromArgb(255, 28, 25, 54)))
        using (var earAccentBrush = new SolidBrush(Color.FromArgb(215, accent.R, accent.G, accent.B)))
        {
            var leftEar = new[]
            {
                new PointF(cx - 10.2f * s, fy - 3.5f * s),
                new PointF(cx - 12.2f * s, fy - 12.8f * s),
                new PointF(cx - 3.8f * s, fy - 9.2f * s),
            };
            var rightEar = new[]
            {
                new PointF(cx + 10.2f * s, fy - 3.5f * s),
                new PointF(cx + 12.2f * s, fy - 12.8f * s),
                new PointF(cx + 3.8f * s, fy - 9.2f * s),
            };
            g.FillPolygon(hairBrush, leftEar);
            g.FillPolygon(hairBrush, rightEar);

            var leftInner = new[]
            {
                new PointF(cx - 9.2f * s, fy - 5.2f * s),
                new PointF(cx - 10.5f * s, fy - 10.6f * s),
                new PointF(cx - 5.4f * s, fy - 8.4f * s),
            };
            var rightInner = new[]
            {
                new PointF(cx + 9.2f * s, fy - 5.2f * s),
                new PointF(cx + 10.5f * s, fy - 10.6f * s),
                new PointF(cx + 5.4f * s, fy - 8.4f * s),
            };
            g.FillPolygon(earAccentBrush, leftInner);
            g.FillPolygon(earAccentBrush, rightInner);
            g.FillEllipse(hairBrush, cx - 11.2f * s, fy - 10.6f * s, 22.4f * s, 19.6f * s);
        }

        // 2. Face
        using (var skinBrush = new SolidBrush(Color.FromArgb(255, 255, 234, 224)))
        {
            g.FillEllipse(skinBrush, cx - 9.4f * s, fy - 6.8f * s, 18.8f * s, 16.8f * s);
        }

        // 3. Bangs
        using (var bangBrush = new SolidBrush(Color.FromArgb(255, 34, 30, 66)))
        {
            var bangs = new[]
            {
                new PointF(cx - 9.6f * s, fy - 3.6f * s),
                new PointF(cx - 7.5f * s, fy - 8.5f * s),
                new PointF(cx, fy - 9.6f * s),
                new PointF(cx + 7.5f * s, fy - 8.5f * s),
                new PointF(cx + 9.6f * s, fy - 3.6f * s),
                new PointF(cx + 5.0f * s, fy - 5.8f * s),
                new PointF(cx + 2.2f * s, fy - 3.2f * s),
                new PointF(cx - 0.5f * s, fy - 5.6f * s),
                new PointF(cx - 3.4f * s, fy - 3.4f * s),
                new PointF(cx - 6.2f * s, fy - 5.7f * s),
            };
            g.FillPolygon(bangBrush, bangs);
        }

        // 4. Blush
        using (var blushBrush = new SolidBrush(Color.FromArgb(115, 255, 130, 160)))
        {
            g.FillEllipse(blushBrush, cx - 7.6f * s, fy + 2.2f * s, 3.4f * s, 1.8f * s);
            g.FillEllipse(blushBrush, cx + 4.2f * s, fy + 2.2f * s, 3.4f * s, 1.8f * s);
        }

        // 5. Eyes
        var eyeOffsetX = 4.2f * s;
        var eyeY = fy + 0.3f * s;
        var gx = (float)(_gazeX * 1.45 * s);
        var gy = (float)(_gazeY * 1.15 * s);
        var isBlinking = _blinkVal > 0.45;

        for (var side = -1; side <= 1; side += 2)
        {
            var ex = cx + side * eyeOffsetX;
            if (heart)
            {
                DrawHeart(g, ex, eyeY, 2.3f * s, Color.FromArgb(255, 255, 86, 132));
            }
            else if (isBlinking || isDone)
            {
                using var lashPen = new Pen(Color.FromArgb(255, 32, 28, 60), 1.6f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(lashPen, ex - 2.6f * s, eyeY - 1.4f * s, 5.2f * s, 3.2f * s, 195, 150);
            }
            else
            {
                var ew = 4.8f * s;
                var eh = 5.4f * s;
                using (var scleraBrush = new SolidBrush(Color.White))
                {
                    g.FillEllipse(scleraBrush, ex - ew / 2f, eyeY - eh / 2f, ew, eh);
                }
                var ix = ex + gx;
                var iy = eyeY + gy;
                var iw = 3.2f * s;
                var ih = 3.9f * s;
                using (var irisBrush = new SolidBrush(accent))
                {
                    g.FillEllipse(irisBrush, ix - iw / 2f, iy - ih / 2f, iw, ih);
                }
                var pw = 1.6f * s;
                var ph = 2.0f * s;
                using (var pupilBrush = new SolidBrush(Color.FromArgb(255, 22, 20, 42)))
                {
                    g.FillEllipse(pupilBrush, ix - pw / 2f, iy - ph / 2f, pw, ph);
                }
                using (var sparkBrush = new SolidBrush(Color.White))
                {
                    g.FillEllipse(sparkBrush, ix - 1.15f * s, iy - 1.45f * s, 1.35f * s, 1.35f * s);
                    g.FillEllipse(sparkBrush, ix + 0.35f * s, iy + 0.55f * s, 0.7f * s, 0.7f * s);
                }
                using var lashPen = new Pen(Color.FromArgb(255, 26, 22, 52), 1.55f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(lashPen, ex - ew / 2f - 0.3f * s, eyeY - eh / 2f, ew + 0.6f * s, eh * 0.85f, 195, 150);
            }
        }

        // 6. Mouth
        var mouthY = fy + 4.4f * s;
        using var mouthPen = new Pen(Color.FromArgb(230, 165, 80, 95), 1.15f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (isListening)
        {
            var mr = (1.1f + drive * 0.9f) * s;
            using var mouthFill = new SolidBrush(Color.FromArgb(230, 215, 95, 120));
            g.FillEllipse(mouthFill, cx - mr, mouthY - mr * 0.8f, mr * 2f, mr * 1.6f);
        }
        else if (isError)
        {
            g.DrawArc(mouthPen, cx - 1.8f * s, mouthY - 0.2f * s, 3.6f * s, 2.2f * s, 195, 150);
        }
        else
        {
            g.DrawArc(mouthPen, cx - 1.8f * s, mouthY - 1.4f * s, 3.6f * s, 2.4f * s, 15, 150);
        }
    }

    private static void DrawOutfit(Graphics g, float cx, float cy, float r, float s)
    {
        var outfit = (_outfit ?? "").Trim();
        if (outfit.Length == 0 || outfit.Equals("None", StringComparison.OrdinalIgnoreCase)) return;

        if (outfit.Equals("Headphones", StringComparison.OrdinalIgnoreCase))
        {
            using (var bandPen = new Pen(Color.FromArgb(245, 238, 240, 246), Math.Max(1.6f, r * 0.16f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawArc(bandPen, cx - r * 1.02f, cy - r * 1.05f, r * 2.04f, r * 2.1f, 195, 150);
            }
            for (var side = -1; side <= 1; side += 2)
            {
                var cupW = r * 0.42f;
                var cupH = r * 0.78f;
                var cupX = cx + side * r * 0.98f;
                var cupRect = new RectangleF(cupX - cupW / 2f, cy - cupH / 2f, cupW, cupH);
                FillRounded(g, cupRect, cupW / 2f, Color.FromArgb(255, 34, 37, 46));
                StrokeRounded(g, cupRect, cupW / 2f, Color.FromArgb(235, 236, 240, 246), Math.Max(1f, r * 0.09f));
                using var dot = new SolidBrush(Color.FromArgb(220, 56, 189, 248));
                var dr = r * 0.11f;
                g.FillEllipse(dot, cupX - dr, cy + cupH * 0.18f - dr, dr * 2, dr * 2);
            }
            _ = s;
            return;
        }

        if (outfit.Equals("Shades", StringComparison.OrdinalIgnoreCase))
        {
            var lensW = r * 0.50f;
            var lensH = r * 0.34f;
            var eyeY = cy + r * 0.03f;
            for (var side = -1; side <= 1; side += 2)
            {
                var lx = cx + side * r * 0.26f;
                var lens = new RectangleF(lx - lensW / 2f, eyeY - lensH / 2f, lensW, lensH);
                FillRounded(g, lens, lensH / 2f, Color.FromArgb(246, 10, 12, 16));
                StrokeRounded(g, lens, lensH / 2f, Color.FromArgb(195, 222, 228, 238), Math.Max(0.8f, r * 0.06f));
                using var glint = new Pen(Color.FromArgb(200, 255, 255, 255), Math.Max(0.8f, r * 0.07f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(glint, lx - lensW * 0.24f, eyeY + lensH * 0.14f, lx + lensW * 0.02f, eyeY - lensH * 0.16f);
            }
            using var bridge = new Pen(Color.FromArgb(220, 222, 228, 238), Math.Max(0.8f, r * 0.07f));
            g.DrawLine(bridge, cx - r * 0.03f, eyeY - lensH * 0.08f, cx + r * 0.03f, eyeY - lensH * 0.08f);
            return;
        }

        if (outfit.Equals("Glasses", StringComparison.OrdinalIgnoreCase))
        {
            var gr = r * 0.25f;
            var eyeY = cy + r * 0.03f;
            using var gp = new Pen(Color.FromArgb(238, 240, 244, 250), Math.Max(1f, r * 0.075f));
            for (var side = -1; side <= 1; side += 2)
            {
                var lx = cx + side * r * 0.27f;
                g.DrawEllipse(gp, lx - gr, eyeY - gr, gr * 2, gr * 2);
            }
            g.DrawLine(gp, cx - r * 0.27f + gr, eyeY, cx + r * 0.27f - gr, eyeY);
            return;
        }

        if (outfit.Equals("Bow", StringComparison.OrdinalIgnoreCase))
        {
            var bx = cx + r * 0.56f;
            var by = cy - r * 0.82f;
            var wing = r * 0.30f;
            using var bowBrush = new SolidBrush(Color.FromArgb(255, 255, 105, 158));
            g.FillEllipse(bowBrush, bx - wing * 1.6f, by - wing * 0.55f, wing * 1.5f, wing * 1.1f);
            g.FillEllipse(bowBrush, bx + wing * 0.1f, by - wing * 0.55f, wing * 1.5f, wing * 1.1f);
            var knot = wing * 0.42f;
            g.FillEllipse(bowBrush, bx - knot, by - knot, knot * 2, knot * 2);
            using var shine = new SolidBrush(Color.FromArgb(200, 255, 255, 255));
            g.FillEllipse(shine, bx - knot * 0.45f, by - knot * 0.5f, knot * 0.55f, knot * 0.55f);
        }
    }

    private static void DrawHeart(Graphics g, float cx, float cy, float size, Color color)
    {
        using var path = new GraphicsPath();
        var sz = size;
        path.AddBezier(cx, cy + sz * 0.75f, cx - sz * 1.35f, cy - sz * 0.05f, cx - sz * 0.75f, cy - sz * 0.95f, cx, cy - sz * 0.35f);
        path.AddBezier(cx, cy - sz * 0.35f, cx + sz * 0.75f, cy - sz * 0.95f, cx + sz * 1.35f, cy - sz * 0.05f, cx, cy + sz * 0.75f);
        path.CloseFigure();
        using var b = new SolidBrush(color);
        g.FillPath(b, path);
        using var shine = new SolidBrush(Color.FromArgb(220, 255, 255, 255));
        g.FillEllipse(shine, cx - sz * 0.54f, cy - sz * 0.56f, sz * 0.34f, sz * 0.34f);
    }

    private static void DrawToolbarIcon(Graphics g, RectangleF r, int idx, int alpha, float s)
    {
        var cx = r.X + r.Width / 2f;
        var cy = r.Y + r.Height / 2f;
        using var pen = new Pen(Color.FromArgb(alpha, 232, 236, 244), 1.35f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (idx == 0) // Now Playing
        {
            g.DrawEllipse(pen, cx - 5f * s, cy + 1f * s, 3.6f * s, 3f * s);
            g.DrawLine(pen, cx - 1.5f * s, cy + 2.5f * s, cx - 1.5f * s, cy - 4.5f * s);
            g.DrawLine(pen, cx - 1.5f * s, cy - 4.5f * s, cx + 4f * s, cy - 3f * s);
        }
        else if (idx == 1) // Recent history
        {
            g.DrawEllipse(pen, cx - 4.6f * s, cy - 4.6f * s, 9.2f * s, 9.2f * s);
            g.DrawLine(pen, cx, cy - 2.6f * s, cx, cy);
            g.DrawLine(pen, cx, cy, cx + 2.4f * s, cy + 1.5f * s);
        }
        else if (idx == 2) // Workspace grid (2x2)
        {
            g.DrawRectangle(pen, cx - 4.5f * s, cy - 4.5f * s, 3.5f * s, 3.5f * s);
            g.DrawRectangle(pen, cx + 1f * s, cy - 4.5f * s, 3.5f * s, 3.5f * s);
            g.DrawRectangle(pen, cx - 4.5f * s, cy + 1f * s, 3.5f * s, 3.5f * s);
            g.DrawRectangle(pen, cx + 1f * s, cy + 1f * s, 3.5f * s, 3.5f * s);
        }
        else // Collapse chevron
        {
            g.DrawLine(pen, cx - 4f * s, cy + 1.5f * s, cx, cy - 2.5f * s);
            g.DrawLine(pen, cx, cy - 2.5f * s, cx + 4f * s, cy + 1.5f * s);
        }
    }

    private static void DrawMediaIcon(Graphics g, RectangleF bounds, int kind, int alpha, float s)
    {
        var cx = bounds.X + bounds.Width / 2f;
        var cy = bounds.Y + bounds.Height / 2f;
        var color = kind == 1 && !_musicPlaying
            ? Color.FromArgb(255, 12, 14, 18)
            : (kind == 1 ? Color.FromArgb(255, 12, 14, 18) : Color.FromArgb(alpha, 250, 250, 252));
        using var brush = new SolidBrush(color);
        if (kind == 0) // Previous
        {
            var bw = 2.2f * s;
            var th = 10f * s;
            g.FillRectangle(brush, cx - 6.5f * s, cy - th / 2f, bw, th);
            g.FillPolygon(brush, new[]
            {
                new PointF(cx - 4.2f * s, cy),
                new PointF(cx + 5.5f * s, cy - th / 2f),
                new PointF(cx + 5.5f * s, cy + th / 2f),
            });
        }
        else if (kind == 1) // Play / Pause
        {
            if (_musicPlaying)
            {
                var bw = 3.2f * s;
                var th = 12f * s;
                g.FillRectangle(brush, cx - 5.4f * s, cy - th / 2f, bw, th);
                g.FillRectangle(brush, cx + 2.2f * s, cy - th / 2f, bw, th);
            }
            else
            {
                var th = 12f * s;
                g.FillPolygon(brush, new[]
                {
                    new PointF(cx - 4.0f * s, cy - th / 2f),
                    new PointF(cx + 6.2f * s, cy),
                    new PointF(cx - 4.0f * s, cy + th / 2f),
                });
            }
        }
        else // Next
        {
            var bw = 2.2f * s;
            var th = 10f * s;
            g.FillRectangle(brush, cx + 4.3f * s, cy - th / 2f, bw, th);
            g.FillPolygon(brush, new[]
            {
                new PointF(cx + 4.2f * s, cy),
                new PointF(cx - 5.5f * s, cy - th / 2f),
                new PointF(cx - 5.5f * s, cy + th / 2f),
            });
        }
    }

    private static PointF GetAvatarCenter(RectangleF rect, float s)
    {
        if (_open && !_voiceActive)
        {
            return new PointF(rect.X + 20f * s + 58f * s, rect.Y + 54f * s + 58f * s);
        }
        var idle = !_voiceActive && string.IsNullOrEmpty(_label) && !HasMusic;
        if (idle)
        {
            return new PointF(rect.X + rect.Width / 2f, rect.Y + rect.Height / 2f);
        }
        var headerH = Math.Min(rect.Height, 48f * s);
        return new PointF(rect.X + 28f * s, rect.Y + headerH / 2f);
    }

    private static Font UiFont(float pt, FontStyle style, float s, bool mono = false)
    {
        var scaleKey = Math.Max(50, (int)Math.Round(s * 100));
        var key = (pt, style, mono, scaleKey);
        if (FontCache.TryGetValue(key, out var cached)) return cached;
        var family = mono ? "Consolas" : "Segoe UI";
        var font = new Font(family, Math.Max(6f, pt * s), style, GraphicsUnit.Point);
        FontCache[key] = font;
        return font;
    }

    private static float EaseOutCubic(float t)
    {
        var x = 1f - Math.Clamp(t, 0f, 1f);
        return 1f - x * x * x;
    }

    private static void FillRounded(Graphics g, RectangleF bounds, float radius, Color color)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        using var path = RoundedRect(bounds, radius);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    private static void StrokeRounded(Graphics g, RectangleF bounds, float radius, Color color, float width)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        using var path = RoundedRect(bounds, radius);
        using var pen = new Pen(color, width);
        g.DrawPath(pen, path);
    }

    private static void DrawRadialGlow(Graphics g, float cx, float cy, float radius, Color color, int alpha)
    {
        if (alpha <= 0 || radius <= 1f) return;
        using var path = new GraphicsPath();
        path.AddEllipse(cx - radius, cy - radius, radius * 2f, radius * 2f);
        using var brush = new PathGradientBrush(path)
        {
            CenterColor = Color.FromArgb(alpha, color.R, color.G, color.B),
            SurroundColors = new[] { Color.FromArgb(0, color.R, color.G, color.B) },
            CenterPoint = new PointF(cx, cy),
        };
        g.FillPath(brush, path);
    }

    private static GraphicsPath TopFlushNotchPath(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Max(1f, Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height)));
        path.AddLine(bounds.Left, bounds.Top, bounds.Right, bounds.Top);
        path.AddLine(bounds.Right, bounds.Top, bounds.Right, bounds.Bottom - d / 2f);
        path.AddArc(new RectangleF(bounds.Right - d, bounds.Bottom - d, d, d), 0, 90);
        path.AddLine(bounds.Right - d / 2f, bounds.Bottom, bounds.Left + d / 2f, bounds.Bottom);
        path.AddArc(new RectangleF(bounds.Left, bounds.Bottom - d, d, d), 90, 90);
        path.CloseFigure();
        return path;
    }

    private static GraphicsPath RoundedRect(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Max(1f, Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height)));
        var arc = new RectangleF(bounds.Location, new SizeF(d, d));
        path.AddArc(arc, 180, 90);
        arc.X = bounds.Right - d;
        path.AddArc(arc, 270, 90);
        arc.Y = bounds.Bottom - d;
        path.AddArc(arc, 0, 90);
        arc.X = bounds.Left;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX { public int cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra; public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x, y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFO { public int biSize, biWidth, biHeight; public short biPlanes, biBitCount; public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant; }
    [StructLayout(LayoutKind.Sequential)] private struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(int exStyle, string cls, string title, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr hWnd, int nIDEvent, uint uElapse, IntPtr lpTimerFunc);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint dwAffinity);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, int dwFlags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr hInstance, IntPtr lpCursorName);
    [DllImport("user32.dll")] private static extern IntPtr SetCursor(IntPtr hCursor);
    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
