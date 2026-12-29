using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using SkiaSharp;

namespace VoxClick.Windows;

/// <summary>
/// Unified, true per-pixel-alpha (UpdateLayeredWindow) vector-painted Dynamic Island
/// notch with clean floating/top-flush layout:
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
    private const int WmLButtonDblClk = 0x0203;
    private const int CsDblClks = 0x0008;
    private const int WmCaptureChanged = 0x0215;
    private const int WmDropFiles = 0x0233;
    private const int WmMouseMove = 0x0200;
    private const int WmEraseBkgnd = 0x0014;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExTopmost = 0x00000008;
    private const int WsExNoActivate = 0x08000000;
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
    private const int IdcSizeNS = 32645;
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
    private static double _curRadius = 14;
    private static readonly SpringRect ShellSpring = new(104, 34, 14, NotchSpringPresets.Open);
    private static readonly SpringValue2 TabThumbSpring = new(0, NotchSpringPresets.Tab);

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
    private static int _page = 0; // v2 tabs: 0 = Home, 1 = Chat, 2 = Jobs, 3 = Settings
    private static bool _voiceActive;
    private static bool _blackout;
    private static bool _fullscreenHidden;
    private static bool _suppressedByAnswer;
    private static HudState _hudState = HudState.Listening;
    private static string _label = "Hello!";
    private static string _body = "";
    private static string _coreMode = "Command";
    private static string _outfit = "None";
    private static bool _musicPlaying;
    private static string _trackTitle = "";
    private static string _musicArtist = "";
    private static Bitmap? _musicArt;
    private static SKBitmap? _musicArtSk;
    private static SKColor _musicTintColor = new(28, 42, 64);
    private static string _musicKey = "";
    private static IReadOnlyList<LyricLine> _musicLyrics = Array.Empty<LyricLine>();
    private static string? _musicRawLrc;
    private static double _musicPosSec;
    private static double _musicDurSec;
    private static DateTimeOffset? _musicTimelineAt;
    private static long _musicPeekUntilTick;
    private static long _artFlipUntilTick;
    private static bool _lyricsViewExpanded = true;
    private static bool _lyricsStripPinned;
    private static double _lyricsScrollY;
    private static double _lyricsScrollVel;
    private static SKSurface? _skSurface;
    private static double _level;
    private static double _smoothedLevel;
    private static readonly double[] _bars = new double[11];
    private static double _phase;
    private static double _blinkVal;
    private static long _nextBlinkTick;
    private static double _gazeX;
    private static double _gazeY;
    private static POINT _lastCursorPos;
    private static long _lastCursorMoveTick;
    private static long _helloUntilTick;
    private static long _lingerUntilTick;
    private static int _lingerTotalMs;
    private static double _userOpacity = 0.98;
    private static int _hoverIndex = -1;
    private static int _pressedIndex = -1;
    private static long _heartUntilTick;
    private static long _dizzyUntilTick;
    private static readonly Queue<long> _boopTicks = new();
    private static long _popupUntilTick;
    private static string _popupKind = "";
    private static string _popupTitle = "";
    private static double? _popupLevel01;
    private static bool _osAnimationsEnabled = true;
    private static long _lastAnimCheckTick;
    private static double _horizontalOffsetDip;
    private static string _notchShape = "Notch";
    private static string _notchMaterial = "Solid";
    private static string _notchTheme = "Nixi";
    private static bool _detached;
    private static double _detachedXFrac = 0.5;
    private static double _detachedYFrac = 0.08;
    private static IntPtr _activeMonitor;

    // Pointer drag state (2D move: horizontal along top edge, or detached anywhere in work area)
    private static bool _dragging;
    private static bool _dragMoved;
    private static bool _mouseTracked;
    private static int _dragStartScreenX;
    private static int _dragStartScreenY;
    private static double _dragStartOffsetDip;
    private static bool _dragStartDetached;
    private static double _dragStartXFrac;
    private static double _dragStartYFrac;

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
    private static bool _teleprompterActive;
    private static string[] _teleprompterWords = Array.Empty<string>();
    private static int _teleprompterIndex;

    // Cached GDI+ text resources (keyed by scale so DPR stays crisp without per-frame fonts)
    private static readonly Dictionary<(float Pt, FontStyle Style, bool Mono, bool Display, int Scale), Font> FontCache = new();
    private static readonly StringFormat SfLeftCenter = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
    private static readonly StringFormat SfCenterCenter = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
    private static readonly StringFormat SfFarCenter = new() { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
    private static readonly StringFormat SfLeftTopWrap = new() { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisWord };

    private sealed record HitZone(RectangleF Bounds, Action OnClick, int Index);
    private static readonly List<HitZone> _hitZones = new();

    // Notch v2 layout, interaction, async stores and micro SFX.
    private const double HomeOpenHeight = 266;
    private const double ChatDefaultHeight = 300;
    private const double ChatMinHeight = 240;
    private const double ChatMaxHeight = 460;
    private const double JobsOpenHeight = 296;
    private const double SettingsOpenHeight = 280;
    private const int ChatGripHitIndex = 92;
    private static double _chatHeight = ChatDefaultHeight;
    private static int _rolodexIndex;
    private static string _lastReply = "";
    private static string _lastReplyTitle = "VoxClick";
    private static string _localVoiceStyle = "";
    private static string _localCaptureMode = "default";
    private static bool _localVoiceReplies;
    private static readonly string[] VoiceStyleIds = { "", "conversation", "operator", "calm", "witty", "nixi" };
    private static readonly string[] VoiceStyleLabels = { "Default", "Conversation", "Operator", "Calm", "Witty", "Nixi" };
    private static readonly string[] OutfitOptions = { "None", "Headphones", "Shades", "Glasses", "Bow" };
    private static readonly int[] OpacityOptions = { 98, 90, 80, 70, 60, 100 };
    private static bool _resizeDragging;
    private static int _resizeStartScreenY;
    private static double _resizeStartHeight;
    private static RectangleF _chatGripRect = RectangleF.Empty;
    private static readonly object V2Gate = new();
    private static bool _v2Loaded;
    private static bool _v2Loading;
    private static readonly object JobsGate = new();
    private static readonly List<JobWorkspaceEntry> _jobs = new();
    private static bool _jobsLoading;
    private static long _jobsFetchedAtMs;
    private static string _jobsError = "";
    private static readonly object HomeGate = new();
    private static string _homeSummaryTasks = "";
    private static long _homeSummaryAtMs;
    private static bool _homeSummaryLoading;
    private static AudioCueBank? _cueBank;

    private sealed class JobWorkspaceEntry
    {
        public string FolderName = "";
        public string Title = "";
        public string Status = "active";
        public string ReportPath = "";
        public string FolderPath = "";
        public DateTimeOffset UpdatedAt = DateTimeOffset.UtcNow;
    }

    private sealed class NotchV2StoreData
    {
        public double ChatHeight { get; set; } = ChatDefaultHeight;
        public string VoiceStyle { get; set; } = "";
        public string CaptureMode { get; set; } = "default";
        public bool VoiceOn { get; set; }
    }

    private static readonly JsonSerializerOptions V2JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static AudioCueBank CueBank => _cueBank ??= AudioCueBank.LoadDefault();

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
        _notchShape = string.Equals(data.NotchShape, "Island", StringComparison.OrdinalIgnoreCase) ? "Island" : "Notch";
        _notchMaterial = string.Equals(data.NotchMaterial, "Glass", StringComparison.OrdinalIgnoreCase) ? "Glass" : "Solid";
        _notchTheme = string.Equals(data.NotchTheme, "Nixi", StringComparison.OrdinalIgnoreCase) ? "Nixi" : "Terminal";
        _detached = data.Detached;
        _detachedXFrac = Math.Clamp(data.DetachedXFrac, 0.0, 1.0);
        _detachedYFrac = Math.Clamp(data.DetachedYFrac, 0.0, 1.0);
        _userOpacity = Math.Clamp(data.OpacityPercent / 100.0, 0.3, 1.0);

        _voiceActive = false;
        _open = false;
        _openedByHover = false;
        _label = "Hello!";
        _body = "";
        _page = 0;
        _pageFrac = 0;
        TabThumbSpring.Snap(0);
        _curRadius = 14;
        _rolodexIndex = 0;
        _resizeDragging = false;
        _chatGripRect = RectangleF.Empty;
        _lastReply = "";
        _lastReplyTitle = "VoxClick";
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
        ShellSpring.Snap(96, 28, 14);
        ShellSpring.MoveTo(_tgtW, _tgtH, 18);
        BeginLoadV2State();
        BeginHomeSummaryLoad();
        _helloUntilTick = Environment.TickCount64 + 2200;
        _nextBlinkTick = Environment.TickCount64 + 2000;
        _lastTickMs = Environment.TickCount64;
        _visible = true;

        FollowCursorDisplay();
        ShowWindow(_hwnd, SwShowNoActivate);
        RenderFrame();
    }

    // Live tool-call card state (affectUI-style)
    private static string _lastToolName = "";
    private static string _lastToolDetail = "";
    private static bool _lastToolError;
    private static bool _lastToolDone;
    private static long _lastToolAtMs;

    public static void SetToolStatus(string toolName, string detail = "", bool isError = false, bool done = false)
    {
        _lastToolName = (toolName ?? "").Trim();
        _lastToolDetail = (detail ?? "").Trim();
        _lastToolError = isError;
        _lastToolDone = done;
        _lastToolAtMs = Environment.TickCount64;
        _forceRender = true;
    }

    public static void SetBlackout(bool enabled)
    {
        if (_blackout == enabled) return;
        _blackout = enabled;
        _forceRender = true;
        if (_visible && _hwnd != IntPtr.Zero) RenderFrame();
    }

    public static void SetMusicState(
        bool playing,
        string title,
        string? artist = null,
        byte[]? artwork = null,
        string? syncedLyrics = null,
        double positionSeconds = 0,
        double durationSeconds = 0,
        DateTimeOffset? timelineUpdatedAt = null)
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
            _musicArtSk?.Dispose();
            _musicArtSk = artwork is { Length: > 0 } ? DecodeSkArtwork(artwork) : null;
            _musicTintColor = SkiaLyricsRenderer.ExtractDominantTint(artwork);
            _lyricsScrollY = 0;
            _lyricsScrollVel = 0;
        }
        else if (_musicArt == null && artwork is { Length: > 0 })
        {
            _musicArt = DecodeArtwork(artwork);
            _musicArtSk?.Dispose();
            _musicArtSk = DecodeSkArtwork(artwork);
            _musicTintColor = SkiaLyricsRenderer.ExtractDominantTint(artwork);
        }

        if (!string.Equals(syncedLyrics, _musicRawLrc, StringComparison.Ordinal))
        {
            _musicRawLrc = syncedLyrics;
            _musicLyrics = string.IsNullOrWhiteSpace(syncedLyrics)
                ? Array.Empty<LyricLine>()
                : LyricsService.ParseLrc(syncedLyrics);
            _lyricsScrollY = 0;
            _lyricsScrollVel = 0;
            if (_open && _page == 1 && !_teleprompterActive)
            {
                _tgtH = ComputeOpenHeightForPage(1);
            }
        }
        _musicPosSec = positionSeconds;
        _musicDurSec = durationSeconds;
        _musicTimelineAt = timelineUpdatedAt;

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

    public static void SetLook(string shape, string material)
    {
        _notchShape = string.Equals(shape, "Island", StringComparison.OrdinalIgnoreCase) ? "Island" : "Notch";
        _notchMaterial = string.Equals(material, "Glass", StringComparison.OrdinalIgnoreCase) ? "Glass" : "Solid";
        _forceRender = true;
    }

    public static void SetTheme(string theme)
    {
        _notchTheme = string.Equals(theme, "Nixi", StringComparison.OrdinalIgnoreCase) ? "Nixi" : "Terminal";
        _forceRender = true;
    }

    private static bool IsNixi => string.Equals(_notchTheme, "Nixi", StringComparison.OrdinalIgnoreCase);

    public static void SnapHome()
    {
        _detached = false;
        _horizontalOffsetDip = 0;
        _activeMonitor = IntPtr.Zero;
        FollowCursorDisplay();
        var d = NotchTaskStore.Load();
        d.Detached = false;
        d.HorizontalOffsetDip = 0;
        NotchTaskStore.Save(d);
        if (!_voiceActive && !_open) UpdateRestingTarget();
        else _forceRender = true;
    }

    public static void TriggerHeartEyes()
    {
        _heartUntilTick = Environment.TickCount64 + 2400;
        _rippleProgress = 0.0;
        _forceRender = true;
    }

    private static void OnMascotBoop()
    {
        var now = Environment.TickCount64;
        _boopTicks.Enqueue(now);
        while (_boopTicks.Count > 0 && now - _boopTicks.Peek() > 3000)
        {
            _boopTicks.Dequeue();
        }
        if (_boopTicks.Count >= 5)
        {
            _boopTicks.Clear();
            _heartUntilTick = 0;
            _dizzyUntilTick = now + 3200;
            _rippleProgress = 0.0;
            _forceRender = true;
        }
        else
        {
            TriggerHeartEyes();
        }
    }

    public static void ShowSystemPopup(string kind, string title, double? level01 = null, int durationMs = 1400)
    {
        var isHint = string.Equals(kind, "hint", StringComparison.OrdinalIgnoreCase);
        if (_voiceActive || (_open && !isHint)) return;
        EnsureWindow();
        if (_hwnd == IntPtr.Zero) return;

        _popupKind = (kind ?? "").Trim();
        _popupTitle = (title ?? "").Trim();
        _popupLevel01 = level01.HasValue ? Math.Clamp(level01.Value, 0.0, 1.0) : null;
        _popupUntilTick = Environment.TickCount64 + Math.Max(400, durationMs);
        _helloUntilTick = 0;

        if (!_open)
        {
            _tgtW = _popupLevel01.HasValue ? 256 : (isHint ? 284 : 228);
            _tgtH = 40;
            if (!_fullscreenHidden && !_suppressedByAnswer)
            {
                FollowCursorDisplay();
                ShowWindow(_hwnd, SwShowNoActivate);
            }
        }
        _forceRender = true;
    }

    public static void TryShowOneTimeHint(string hintKey, string message)
    {
        if (string.IsNullOrWhiteSpace(hintKey) || string.IsNullOrWhiteSpace(message)) return;
        var data = NotchTaskStore.Load();
        data.HintsShown ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!data.HintsShown.Add(hintKey)) return;
        NotchTaskStore.Save(data);
        ShowSystemPopup("hint", message, null, 2800);
    }

    public static void SetFullscreenHidden(bool hidden)
    {
        _fullscreenHidden = hidden;
        if (_hwnd == IntPtr.Zero) return;
        if ((hidden || _suppressedByAnswer) && !_voiceActive && !_open && !_openedByHover) ShowWindow(_hwnd, SwHide);
        else if (_visible) ShowWindow(_hwnd, SwShowNoActivate);
    }

    public static void SetSuppressedByAnswer(bool suppressed)
    {
        _suppressedByAnswer = suppressed;
        if (_hwnd == IntPtr.Zero) return;
        if (suppressed && !_voiceActive)
        {
            _open = false;
            _openedByHover = false;
            ShowWindow(_hwnd, SwHide);
        }
        else if (_visible && !_fullscreenHidden)
        {
            ShowWindow(_hwnd, SwShowNoActivate);
        }
    }

    public static void ShowVoiceState(HudState state, string? label, string? body, string? modeLabel = null)
    {
        EnsureWindow();
        if (_hwnd == IntPtr.Zero) return;

        _open = false;
        _openedByHover = false;
        _suppressedByAnswer = false;
        _voiceActive = true;
        _hudState = state;
        _label = string.IsNullOrWhiteSpace(label) ? HudPresentation.Spec(state).Label : label.Trim();
        _body = (body ?? "").Trim();
        if (_body.Length > 0 || state == HudState.Answer || state == HudState.Error || state == HudState.Done)
        {
            _lastReplyTitle = _label;
            _lastReply = _body.Length > 0 ? _body : _label;
        }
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
            _tgtW = state == HudState.Answer ? 560 : 540;
            var maxLines = state == HudState.Answer ? 10 : 6;
            var lines = Math.Clamp(EstimateLines(_body), 1, maxLines);
            _tgtH = Math.Clamp(64 + lines * 21, 96, 290);
        }

        var combined = string.IsNullOrEmpty(_body) ? _label : $"{_label} {_body}";
        var wordCount = combined.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        if (state == HudState.Done)
        {
            _lingerTotalMs = Math.Clamp(1300 + wordCount * 260, 1500, 5000);
            _lingerUntilTick = Environment.TickCount64 + _lingerTotalMs;
        }
        else if (state == HudState.Answer)
        {
            _lingerTotalMs = Math.Clamp(8000 + wordCount * 320, 14000, 45000);
            _lingerUntilTick = Environment.TickCount64 + _lingerTotalMs;
        }
        else if (state == HudState.Error) { _lingerTotalMs = 6000; _lingerUntilTick = Environment.TickCount64 + _lingerTotalMs; }

        FollowCursorDisplay();
        ShowWindow(_hwnd, SwShowNoActivate);
        _forceRender = true;
    }

    public static void SetLevel(double level) => _level = Math.Clamp(level, 0, 1);

    public static void EndVoiceToResting()
    {
        _voiceActive = false;
        _suppressedByAnswer = false;
        _body = "";
        _lingerUntilTick = 0;
        if (!_open) UpdateRestingTarget();
        if (_hwnd != IntPtr.Zero && _visible && !_fullscreenHidden)
        {
            ShowWindow(_hwnd, SwShowNoActivate);
        }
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
            _tgtW = 640;
            _tgtH = ComputeOpenHeightForPage(_page);
            _contentFade = 0.15;
            _rippleProgress = 0.0;
            _helloUntilTick = 0;
            FollowCursorDisplay();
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

        // Top-edge peek strip so sliding the cursor to the top-center bezel pops the notch open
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

    public static void StartTeleprompter(string script)
    {
        var words = (script ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return;
        EnsureWindow();
        if (_hwnd == IntPtr.Zero) return;
        _teleprompterActive = true;
        _teleprompterWords = words;
        _teleprompterIndex = 0;
        _voiceActive = false;
        _open = true;
        _openedByHover = false;
        _tgtW = 640;
        _tgtH = 104;
        _forceRender = true;
        FollowCursorDisplay();
        ShowWindow(_hwnd, SwShowNoActivate);
    }

    public static void AdvanceTeleprompter(string? spokenText)
    {
        if (!_teleprompterActive || _teleprompterWords.Length == 0) return;
        var spoken = (spokenText ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (spoken.Length == 0) return;
        var last = spoken[^1].Trim('.', ',', '!', '?', ';', ':');
        for (var i = _teleprompterIndex; i < Math.Min(_teleprompterWords.Length, _teleprompterIndex + 6); i++)
        {
            var candidate = _teleprompterWords[i].Trim('.', ',', '!', '?', ';', ':');
            if (string.Equals(candidate, last, StringComparison.OrdinalIgnoreCase))
            {
                _teleprompterIndex = i + 1;
                _forceRender = true;
                break;
            }
        }
    }

    public static void StopTeleprompter()
    {
        _teleprompterActive = false;
        _teleprompterWords = Array.Empty<string>();
        _teleprompterIndex = 0;
        _open = false;
        UpdateRestingTarget();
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

    internal static string FormatRelativeTime(DateTimeOffset then, DateTimeOffset now)
    {
        var delta = now - then;
        if (delta.TotalSeconds < 60) return "just now";
        if (delta.TotalMinutes < 60) return $"{(int)delta.TotalMinutes}m ago";
        if (delta.TotalHours < 24) return $"{(int)delta.TotalHours}h ago";
        if (delta.TotalDays < 2) return "yesterday";
        return $"{(int)delta.TotalDays}d ago";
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

    private static double GetChatHeight()
    {
        lock (V2Gate) return Math.Clamp(_chatHeight, ChatMinHeight, ChatMaxHeight);
    }

    private static void SetChatHeight(double height)
    {
        lock (V2Gate) _chatHeight = Math.Clamp(height, ChatMinHeight, ChatMaxHeight);
    }

    private static double ComputeOpenHeightForPage(int page)
    {
        return page switch
        {
            0 => HomeOpenHeight,
            1 => GetChatHeight(),
            2 => JobsOpenHeight,
            3 => SettingsOpenHeight,
            _ => 266,
        };
    }

    private static void SetPage(int page)
    {
        _page = Math.Clamp(page, 0, 3);
        TabThumbSpring.MoveTo(_page);
        if (_open && !_teleprompterActive)
        {
            _tgtH = ComputeOpenHeightForPage(_page);
        }
        if (_page == 0) BeginHomeSummaryLoad();
        else if (_page == 1) BeginLoadV2State();
        else if (_page == 2) BeginLoadJobs();
        _forceRender = true;
    }

    // ── Notch v2 async stores & helpers ────────────────────────────────────
    private static string V2StorePath => Path.Combine(AppPaths.DataDirectory, "notch-v2.json");

    private static void PlayCue(string name)
    {
        try { CueBank.TryPlaySfx(name); } catch { }
    }

    private static void BeginLoadV2State()
    {
        if (_v2Loaded || _v2Loading) return;
        _v2Loading = true;
        Task.Run(() =>
        {
            NotchV2StoreData? saved = null;
            try
            {
                var path = V2StorePath;
                if (File.Exists(path))
                {
                    saved = JsonSerializer.Deserialize<NotchV2StoreData>(File.ReadAllText(path), V2JsonOpts);
                }
            }
            catch { }
            lock (V2Gate)
            {
                if (saved != null)
                {
                    _chatHeight = saved.ChatHeight > 0
                        ? Math.Clamp(saved.ChatHeight, ChatMinHeight, ChatMaxHeight)
                        : ChatDefaultHeight;
                    _localVoiceStyle = saved.VoiceStyle ?? "";
                    _localCaptureMode = string.Equals(saved.CaptureMode, "app", StringComparison.OrdinalIgnoreCase) ? "app" : "default";
                    _localVoiceReplies = saved.VoiceOn;
                }
                _v2Loaded = true;
                _v2Loading = false;
            }
            _forceRender = true;
        });
    }

    private static void SaveV2StateAsync()
    {
        NotchV2StoreData snapshot;
        lock (V2Gate)
        {
            snapshot = new NotchV2StoreData
            {
                ChatHeight = _chatHeight,
                VoiceStyle = _localVoiceStyle,
                CaptureMode = _localCaptureMode,
                VoiceOn = _localVoiceReplies,
            };
        }
        Task.Run(() =>
        {
            try
            {
                var path = V2StorePath;
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, V2JsonOpts));
                File.Move(tmp, path, overwrite: true);
            }
            catch { }
        });
    }

    private static void BeginHomeSummaryLoad()
    {
        if (_homeSummaryLoading) return;
        _homeSummaryLoading = true;
        Task.Run(() =>
        {
            var summary = "All caught up";
            try
            {
                var data = NotchTaskStore.Load();
                var pending = 0;
                for (var i = 0; i < data.Tasks.Count; i++) if (!data.Tasks[i].Done) pending++;
                summary = pending == 0
                    ? "All caught up"
                    : $"{pending} active task{(pending == 1 ? "" : "s")}";
                if (data.StreakCount > 0) summary += $" · {data.StreakCount}d streak";
            }
            catch { }
            lock (HomeGate)
            {
                _homeSummaryTasks = summary;
                _homeSummaryAtMs = Environment.TickCount64;
                _homeSummaryLoading = false;
            }
            _forceRender = true;
        });
    }

    private static void BeginLoadJobs()
    {
        lock (JobsGate)
        {
            if (_jobsLoading) return;
            _jobsLoading = true;
        }
        var jobsDir = Path.Combine(AppPaths.DataDirectory, "jobs");
        Task.Run(() =>
        {
            var loaded = new List<JobWorkspaceEntry>();
            string error = "";
            try
            {
                loaded = LoadJobsFromDisk(jobsDir);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            lock (JobsGate)
            {
                _jobs.Clear();
                if (loaded.Count > 8) loaded.RemoveRange(8, loaded.Count - 8);
                _jobs.AddRange(loaded);
                _jobsError = error;
                _jobsLoading = false;
                _jobsFetchedAtMs = Environment.TickCount64;
            }
            _forceRender = true;
        });
    }

    private static List<JobWorkspaceEntry> LoadJobsFromDisk(string jobsDir)
    {
        var results = new List<JobWorkspaceEntry>();
        if (!Directory.Exists(jobsDir)) return results;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var workIndex = Path.Combine(jobsDir, "WORK.md");
        if (File.Exists(workIndex))
        {
            try
            {
                foreach (var raw in File.ReadLines(workIndex))
                {
                    var line = raw.Trim();
                    if (!line.StartsWith("- [", StringComparison.Ordinal)) continue;
                    var close = line.IndexOf(']');
                    if (close < 0) continue;
                    var status = line.Substring(2, close - 2).Trim();
                    var title = "";
                    var titleStart = line.IndexOf("**", close, StringComparison.Ordinal);
                    if (titleStart >= 0)
                    {
                        var titleEnd = line.IndexOf("**", titleStart + 2, StringComparison.Ordinal);
                        if (titleEnd > titleStart) title = line.Substring(titleStart + 2, titleEnd - titleStart - 2).Trim();
                    }
                    var folder = "";
                    var linkStart = line.IndexOf("](", close, StringComparison.Ordinal);
                    if (linkStart >= 0)
                    {
                        var linkEnd = line.IndexOf(')', linkStart + 2);
                        if (linkEnd > linkStart)
                        {
                            var rel = line.Substring(linkStart + 2, linkEnd - linkStart - 2);
                            var slash = rel.IndexOf('/');
                            folder = slash > 0 ? rel.Substring(0, slash) : rel.TrimEnd('/');
                        }
                    }
                    if (folder.Length == 0) continue;
                    if (seen.Contains(folder)) continue;
                    var folderPath = Path.Combine(jobsDir, folder);
                    if (!Directory.Exists(folderPath)) continue;
                    var reportPath = Path.Combine(folderPath, "report.md");
                    var entry = BuildJobEntry(folder, folderPath, reportPath, title, status);
                    results.Add(entry);
                    seen.Add(folder);
                }
            }
            catch { }
        }

        try
        {
            var dirs = new List<DirectoryInfo>(new DirectoryInfo(jobsDir).GetDirectories());
            dirs.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            for (var i = 0; i < dirs.Count && results.Count < 8; i++)
            {
                var dir = dirs[i];
                if (seen.Contains(dir.Name)) continue;
                var reportPath = Path.Combine(dir.FullName, "report.md");
                results.Add(BuildJobEntry(dir.Name, dir.FullName, reportPath, "", "active"));
                seen.Add(dir.Name);
            }
        }
        catch { }

        results.Sort((a, b) => b.UpdatedAt.CompareTo(a.UpdatedAt));
        return results;
    }

    private static JobWorkspaceEntry BuildJobEntry(string folderName, string folderPath, string reportPath, string fallbackTitle, string fallbackStatus)
    {
        var entry = new JobWorkspaceEntry
        {
            FolderName = folderName,
            FolderPath = folderPath,
            ReportPath = reportPath,
            Title = string.IsNullOrWhiteSpace(fallbackTitle) ? folderName : fallbackTitle,
            Status = string.IsNullOrWhiteSpace(fallbackStatus) ? "active" : fallbackStatus.ToLowerInvariant(),
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        try
        {
            if (Directory.Exists(folderPath))
            {
                entry.UpdatedAt = new DateTimeOffset(Directory.GetLastWriteTimeUtc(folderPath), TimeSpan.Zero);
            }
            if (File.Exists(reportPath))
            {
                entry.UpdatedAt = new DateTimeOffset(File.GetLastWriteTimeUtc(reportPath), TimeSpan.Zero);
                var lines = 0;
                foreach (var raw in File.ReadLines(reportPath))
                {
                    if (++lines > 60) break;
                    var line = raw.Trim();
                    if (line.StartsWith("# ", StringComparison.Ordinal) && entry.Title.Length == 0 || line.StartsWith("# ", StringComparison.Ordinal) && entry.Title == folderName)
                    {
                        var heading = line.Substring(2).Trim();
                        if (heading.Length > 0) entry.Title = heading;
                    }
                    else if (line.StartsWith("- **Status**:", StringComparison.OrdinalIgnoreCase))
                    {
                        var status = line.Substring("- **Status**:".Length).Trim().Trim('`', ' ', '*');
                        if (status.Length > 0) entry.Status = status.ToLowerInvariant();
                    }
                }
            }
        }
        catch { }
        if (string.Equals(entry.Status, "finalized", StringComparison.OrdinalIgnoreCase)
            || string.Equals(entry.Status, "final", StringComparison.OrdinalIgnoreCase)
            || string.Equals(entry.Status, "completed", StringComparison.OrdinalIgnoreCase)
            || string.Equals(entry.Status, "done", StringComparison.OrdinalIgnoreCase))
        {
            entry.Status = "done";
        }
        else if (string.Equals(entry.Status, "failed", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(entry.Status, "error", StringComparison.OrdinalIgnoreCase))
        {
            entry.Status = "error";
        }
        else if (string.Equals(entry.Status, "active", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(entry.Status, "running", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(entry.Status, "paused", StringComparison.OrdinalIgnoreCase))
        {
            entry.Status = entry.Status.ToLowerInvariant();
        }
        return entry;
    }

    private static AppState? CurrentAppState()
    {
        try { return (Microsoft.UI.Xaml.Application.Current as App)?.GetService<AppState>(); }
        catch { return null; }
    }

    private static void OpenComposer()
    {
        PlayCue("whoosh");
        _openedByHover = false;
        if (_open) ToggleOpen();
        _onOpenWorkspace?.Invoke();
    }

    private static void CycleCoreMode()
    {
        _coreMode = _coreMode switch
        {
            "Command" => "Dictate",
            "Dictate" => "Write",
            _ => "Command",
        };
        _segThumb = ModeIndex(_coreMode);
        try
        {
            var d = NotchTaskStore.Load();
            d.CoreMode = _coreMode;
            NotchTaskStore.Save(d);
        }
        catch { }
        _forceRender = true;
    }

    private static void CycleVoiceStyle()
    {
        var state = CurrentAppState();
        var cur = (state?.VoiceStyle ?? _localVoiceStyle ?? "").Trim().ToLowerInvariant();
        var i = Array.IndexOf(VoiceStyleIds, cur);
        var next = VoiceStyleIds[(i + 1 + VoiceStyleIds.Length) % VoiceStyleIds.Length];
        if (state != null) state.VoiceStyle = next;
        else { _localVoiceStyle = next; SaveV2StateAsync(); }
        _forceRender = true;
    }

    private static void ToggleVoiceReplies()
    {
        var state = CurrentAppState();
        if (state != null) state.VoiceOn = !state.VoiceOn;
        else { _localVoiceReplies = !_localVoiceReplies; SaveV2StateAsync(); }
        _forceRender = true;
    }

    private static void ToggleBlackout()
    {
        var state = CurrentAppState();
        var next = !(state?.Blackout ?? _blackout);
        if (state != null) state.Blackout = next;
        SetBlackout(next);
        _forceRender = true;
    }

    private static void ToggleCaptureMode()
    {
        var state = CurrentAppState();
        var cur = state?.CaptureMode ?? _localCaptureMode;
        var next = string.Equals(cur, "app", StringComparison.OrdinalIgnoreCase) ? "default" : "app";
        if (state != null) state.CaptureMode = next;
        else { _localCaptureMode = next; SaveV2StateAsync(); }
        _forceRender = true;
    }

    private static void CycleTheme()
    {
        var next = IsNixi ? "Terminal" : "Nixi";
        SetTheme(next);
        Task.Run(() =>
        {
            try
            {
                var d = NotchTaskStore.Load();
                d.NotchTheme = next;
                NotchTaskStore.Save(d);
            }
            catch { }
        });
    }

    private static void CycleOutfit()
    {
        var cur = string.IsNullOrWhiteSpace(_outfit) ? "None" : _outfit;
        var i = Array.IndexOf(OutfitOptions, cur);
        var next = OutfitOptions[(i + 1 + OutfitOptions.Length) % OutfitOptions.Length];
        SetOutfit(next);
        Task.Run(() =>
        {
            try
            {
                var d = NotchTaskStore.Load();
                d.Outfit = next;
                NotchTaskStore.Save(d);
            }
            catch { }
        });
    }

    private static void CycleOpacity()
    {
        var cur = (int)Math.Round(Math.Clamp(_userOpacity, 0.3, 1.0) * 100.0);
        var i = Array.IndexOf(OpacityOptions, cur);
        var next = i >= 0 ? OpacityOptions[(i + 1) % OpacityOptions.Length] : 98;
        SetOpacityPercent(next);
        Task.Run(() =>
        {
            try
            {
                var d = NotchTaskStore.Load();
                d.OpacityPercent = next;
                NotchTaskStore.Save(d);
            }
            catch { }
        });
    }

    private static void OpenAllSettings()
    {
        try
        {
            var app = Microsoft.UI.Xaml.Application.Current as App;
            var state = CurrentAppState();
            if (app == null || state == null) return;
            app.ParkWindow("commandBox");
            app.GetOrCreateWindow("settings", () => new VoxClick.Windows.UI.SettingsWindow(state));
        }
        catch { }
    }

    private static void UpdateRestingTarget()
    {
        var now = Environment.TickCount64;
        if (HasMusic)
        {
            var peek = _musicPeekUntilTick > now;
            var hasLyrics = _musicLyrics.Count > 0;
            _label = _trackTitle;
            if (_lyricsStripPinned && hasLyrics)
            {
                _tgtW = 420;
                _tgtH = 46;
            }
            else
            {
                // Keep the resting music capsule tight and balanced (album art,
                // title, equalizer). Lyrics are only rendered when a line is
                // active, so a wide 348px pill created a dead black void.
                _tgtW = peek ? 364 : (hasLyrics ? 272 : 248);
                _tgtH = peek ? 52 : 38;
            }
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
            style = CsDblClks,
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
            CaptureExclusion.Apply(_hwnd);
            try { DragAcceptFiles(_hwnd, true); } catch { }
        }
    }

    public static void Shutdown()
    {
        _visible = false;
        _dibGraphics?.Dispose();
        _dibGraphics = null;
        _dibGdiPlus?.Dispose();
        _dibGdiPlus = null;
        if (_memDc != IntPtr.Zero && _dibOldBmp != IntPtr.Zero)
        {
            SelectObject(_memDc, _dibOldBmp);
        }
        _dibOldBmp = IntPtr.Zero;
        if (_dibBmp != IntPtr.Zero)
        {
            DeleteObject(_dibBmp);
            _dibBmp = IntPtr.Zero;
        }
        if (_memDc != IntPtr.Zero)
        {
            DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
        _dibBits = IntPtr.Zero;
        _dibW = 0;
        _dibH = 0;
        _musicArt?.Dispose();
        _musicArt = null;
        _musicArtSk?.Dispose();
        _musicArtSk = null;
        _skSurface?.Dispose();
        _skSurface = null;
        _mascotBitmap?.Dispose();
        _mascotBitmap = null;
        foreach (var font in FontCache.Values) font.Dispose();
        FontCache.Clear();
        SfLeftCenter.Dispose();
        SfCenterCenter.Dispose();
        SfFarCenter.Dispose();
        SfLeftTopWrap.Dispose();
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }

    public static void TickFromVSync()
    {
        try
        {
            TickFromVSyncCore();
        }
        catch { }
    }

    private static void TickFromVSyncCore()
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

        if (_popupUntilTick > 0 && now >= _popupUntilTick)
        {
            _popupUntilTick = 0;
            _popupKind = "";
            _popupTitle = "";
            _popupLevel01 = null;
            if (!_voiceActive && !_open) UpdateRestingTarget();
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

        if (_open && !_voiceActive)
        {
            if (_page == 0 && _homeSummaryAtMs > 0 && now - _homeSummaryAtMs > 5000) BeginHomeSummaryLoad();
            if (_page == 2 && _jobsFetchedAtMs > 0 && now - _jobsFetchedAtMs > 5000) BeginLoadJobs();
        }

        var animEnabled = AreOsAnimationsEnabled(now);
        if (!animEnabled)
        {
            _curW = _tgtW;
            _curH = _tgtH;
            _velW = 0;
            _velH = 0;
            _curRadius = _open ? 24.0 : 14.0;
            ShellSpring.Snap(_tgtW, _tgtH, _curRadius);
            TabThumbSpring.Snap(_page);
            _rippleProgress = 1.0;
            _contentFade = 1.0;
            _segThumb = ModeIndex(_coreMode);
            _pageFrac = _page;
            _blinkVal = 0.0;
            _smoothedLevel = _level;
        }
        else
        {
            // Notch v2: SpringRect drives width, height and corner radius.
            var closing = _tgtW < _curW || _tgtH < _curH;
            ShellSpring.SetSpring(closing ? NotchSpringPresets.Close : NotchSpringPresets.Open);
            ShellSpring.MoveTo(_tgtW, _tgtH, _open ? 24.0 : 14.0);
            ShellSpring.Step(dt);
            if (ShellSpring.Width.Position < 64.0) { ShellSpring.Width.Position = 64.0; ShellSpring.Width.Velocity = 0; }
            if (ShellSpring.Height.Position < 22.0) { ShellSpring.Height.Position = 22.0; ShellSpring.Height.Velocity = 0; }
            _curW = ShellSpring.CurrentWidth;
            _curH = ShellSpring.CurrentHeight;
            _velW = ShellSpring.Width.Velocity;
            _velH = ShellSpring.Height.Velocity;
            _curRadius = ShellSpring.CurrentCornerRadius;
            if (Math.Abs(_tgtW - _curW) < 0.15 && Math.Abs(_velW) < 0.5) { ShellSpring.Width.Snap(_tgtW); _curW = _tgtW; _velW = 0; }
            if (Math.Abs(_tgtH - _curH) < 0.15 && Math.Abs(_velH) < 0.5) { ShellSpring.Height.Snap(_tgtH); _curH = _tgtH; _velH = 0; }

            if (_rippleProgress < 1.0) _rippleProgress = Math.Min(1.0, _rippleProgress + dt * 2.4);
            _contentFade = Math.Min(1.0, _contentFade + dt * 6.5);

            var segTarget = ModeIndex(_coreMode);
            _segThumb += (segTarget - _segThumb) * (1.0 - Math.Exp(-16.0 * dt));
            _pageFrac += (_page - _pageFrac) * (1.0 - Math.Exp(-16.0 * dt));
            TabThumbSpring.MoveTo(_page);
            TabThumbSpring.Step(dt);

            // Critically-damped spring for live lyrics line scrolling
            if (HasTrack && _musicLyrics.Count > 0)
            {
                var posNow = LyricsService.EstimatePosition(
                    new NowPlayingInfo(_trackTitle, _musicArtist, _musicPlaying, null, null, "", _musicPosSec, _musicDurSec, _musicTimelineAt),
                    DateTimeOffset.UtcNow);
                var targetLine = Math.Max(0, LyricsService.ActiveLineIndex(_musicLyrics, posNow));
                var lStiff = 150.0;
                var lDamp = 24.5;
                var lAcc = (targetLine - _lyricsScrollY) * lStiff - _lyricsScrollVel * lDamp;
                _lyricsScrollVel += lAcc * dt;
                _lyricsScrollY += _lyricsScrollVel * dt;
                if (Math.Abs(targetLine - _lyricsScrollY) < 0.002 && Math.Abs(_lyricsScrollVel) < 0.01)
                {
                    _lyricsScrollY = targetLine;
                    _lyricsScrollVel = 0;
                }
            }
        }
        var segTargetCheck = ModeIndex(_coreMode);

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
            if (_lastCursorMoveTick == 0 || cur.x != _lastCursorPos.x || cur.y != _lastCursorPos.y)
            {
                _lastCursorPos = cur;
                _lastCursorMoveTick = now;
            }
            var idleCursorMs = now - _lastCursorMoveTick;

            var mon = _activeMonitor != IntPtr.Zero ? _activeMonitor : FollowCursorDisplay();
            if (mon == IntPtr.Zero) mon = MonitorFromWindow(GetForegroundWindow(), MonitorDefaultToNearest);
            _scale = GetMonitorScale(mon);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            int mx = 0, my = 0, mw = GetSystemMetrics(0);
            int wx = 0, wy = 0, ww = mw, wh = Math.Max(480, GetSystemMetrics(1));
            if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
            {
                mx = mi.rcMonitor.Left;
                my = mi.rcMonitor.Top;
                mw = Math.Max(640, mi.rcMonitor.Right - mi.rcMonitor.Left);
                wx = mi.rcWork.Left;
                wy = mi.rcWork.Top;
                ww = Math.Max(640, mi.rcWork.Right - mi.rcWork.Left);
                wh = Math.Max(480, mi.rcWork.Bottom - mi.rcWork.Top);
            }

            // Smoothly track cursor with the visor eyes (resting, hover, open, notifications)
            var scaleF = (float)_scale;
            var pillW = (float)(_curW * _scale);
            var pillH = (float)(_curH * _scale);
            float rectX, rectY;
            if (_detached)
            {
                rectX = wx + (float)(Math.Clamp(_detachedXFrac, 0.0, 1.0) * Math.Max(0f, ww - pillW));
                rectY = wy + (float)(Math.Clamp(_detachedYFrac, 0.0, 1.0) * Math.Max(0f, wh - pillH));
            }
            else
            {
                rectX = mx + (mw - pillW) / 2f + (float)(_horizontalOffsetDip * _scale);
                rectY = _notchShape == "Island" ? my + 8f * scaleF : my;
            }
            var face = GetAvatarCenter(new RectangleF(rectX, rectY, pillW, pillH), scaleF);
            var (tgtGx, tgtGy) = ComputeCursorGaze(cur.x, cur.y, (int)Math.Round(face.X), (int)Math.Round(face.Y), _scale);
            if (!_voiceActive && idleCursorMs > 15000)
            {
                tgtGx = Math.Sin(_phase * 0.22) * 0.55;
                tgtGy = Math.Cos(_phase * 0.35) * 0.35;
            }
            if (!_voiceActive && idleCursorMs > 45000)
            {
                _blinkVal = 0.72;
            }
            var gazeLerp = 1.0 - Math.Exp(-18.0 * dt);
            _gazeX += (tgtGx - _gazeX) * gazeLerp;
            _gazeY += (tgtGy - _gazeY) * gazeLerp;

            if (!_voiceActive && !_fullscreenHidden && !_suppressedByAnswer)
            {
                var pointerDown = (GetAsyncKeyState(0x01) & 0x8000) != 0;
                bool insideNotch;
                if (_detached)
                {
                    var margin = (_open ? 36f : 12f) * scaleF;
                    insideNotch = cur.x >= rectX - margin && cur.x <= rectX + pillW + margin
                                  && cur.y >= rectY - margin && cur.y <= rectY + pillH + margin;
                }
                else
                {
                    var hoverMon = !_open ? MonitorFromPoint(cur, MonitorDefaultToNearest) : mon;
                    if (hoverMon == IntPtr.Zero) hoverMon = mon;
                    int hmx = mx, hmy = my, hmw = mw;
                    var hoverScale = _scale;
                    if (hoverMon != mon && hoverMon != IntPtr.Zero)
                    {
                        hoverScale = GetMonitorScale(hoverMon);
                        var hmi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                        if (GetMonitorInfo(hoverMon, ref hmi))
                        {
                            hmx = hmi.rcMonitor.Left;
                            hmy = hmi.rcMonitor.Top;
                            hmw = Math.Max(640, hmi.rcMonitor.Right - hmi.rcMonitor.Left);
                        }
                    }
                    insideNotch = IsPointInHoverZone(cur.x, cur.y, hmx, hmy, hmw, _curW, _curH, hoverScale, _open, _horizontalOffsetDip * hoverScale);
                }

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
                          || _dizzyUntilTick > now
                          || _artFlipUntilTick > now
                          || _popupUntilTick > now
                          || Math.Abs(_segThumb - segTargetCheck) > 0.004
                          || Math.Abs(_pageFrac - _page) > 0.004
                          || Math.Abs(TabThumbSpring.Position - _page) > 0.004
                          || Math.Abs(_curRadius - (_open ? 24.0 : 14.0)) > 0.01
                          || gazeDelta > 0.003;

        if ((_fullscreenHidden || _suppressedByAnswer) && !_voiceActive && !_open && !_openedByHover && Math.Abs(_curW - _tgtW) < 2.0)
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
            if (_resizeDragging) { UpdateResizeDrag(); return IntPtr.Zero; }
            if (_dragging) UpdateDrag();
            return IntPtr.Zero;
        }
        if (msg == WmMouseLeave)
        {
            _mouseTracked = false;
            if (!_dragging && !_resizeDragging && _hoverIndex != -1)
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
                if (_resizeDragging || _hoverIndex == ChatGripHitIndex)
                {
                    SetCursor(LoadCursor(IntPtr.Zero, (IntPtr)IdcSizeNS));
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
        if (msg == WmDropFiles)
        {
            var hDrop = wParam;
            try
            {
                var count = DragQueryFile(hDrop, 0xFFFFFFFF, null, 0);
                for (uint i = 0; i < count; i++)
                {
                    var len = DragQueryFile(hDrop, i, null, 0);
                    if (len > 0)
                    {
                        var sb = new System.Text.StringBuilder((int)len + 2);
                        if (DragQueryFile(hDrop, i, sb, (uint)sb.Capacity) > 0)
                        {
                            ShelfStore.AddPath(sb.ToString());
                        }
                    }
                }
                if (count > 0 && !_voiceActive)
                {
                    _helloUntilTick = 0;
                    SetPage(0);
                    if (!_open) ToggleOpen();
                    _forceRender = true;
                }
            }
            finally
            {
                DragFinish(hDrop);
            }
            return IntPtr.Zero;
        }
        if (msg == WmCaptureChanged)
        {
            if (_resizeDragging)
            {
                _resizeDragging = false;
                SetChatHeight(_tgtH);
                SaveV2StateAsync();
            }
            _dragging = false;
            _dragMoved = false;
            _pressedIndex = -1;
            return IntPtr.Zero;
        }
        if (msg == WmLButtonDblClk)
        {
            if (!_voiceActive)
            {
                ReleaseCapture();
                _dragging = false;
                _dragMoved = false;
                _pressedIndex = -1;
                if (_detached)
                {
                    SnapHome();
                }
                else
                {
                    _openedByHover = false;
                    ToggleOpen();
                }
            }
            return IntPtr.Zero;
        }
        if (msg == WmLButtonDown)
        {
            if (!_voiceActive)
            {
                var pt = PointFromLParam(lParam);
                UpdateHover(pt);
                if (_open && _page == 1 && !_chatGripRect.IsEmpty && _chatGripRect.Contains(pt))
                {
                    _resizeDragging = true;
                    _pressedIndex = ChatGripHitIndex;
                    _dragging = false;
                    _dragMoved = false;
                    _resizeStartHeight = Math.Clamp(_tgtH, ChatMinHeight, ChatMaxHeight);
                    if (GetCursorPos(out var rcp)) _resizeStartScreenY = rcp.y;
                    _hoverEnterSinceTick = 0;
                    SetCapture(hWnd);
                    _forceRender = true;
                    return IntPtr.Zero;
                }
                _pressedIndex = HitTest(pt);
                _dragging = _pressedIndex < 0;
                _dragMoved = false;
                if (GetCursorPos(out var cp))
                {
                    _dragStartScreenX = cp.x;
                    _dragStartScreenY = cp.y;
                }
                _dragStartOffsetDip = _horizontalOffsetDip;
                _dragStartDetached = _detached;
                _dragStartXFrac = _detachedXFrac;
                _dragStartYFrac = _detachedYFrac;
                _hoverEnterSinceTick = 0;
                SetCapture(hWnd);
                _forceRender = true;
            }
            return IntPtr.Zero;
        }
        if (msg == WmLButtonUp)
        {
            var wasResize = _resizeDragging;
            _resizeDragging = false;
            ReleaseCapture();
            var wasDragging = _dragging;
            var moved = _dragMoved;
            _dragging = false;
            _dragMoved = false;
            _pressedIndex = -1;
            if (wasResize)
            {
                SetChatHeight(_tgtH);
                SaveV2StateAsync();
                PlayCue("tuck");
                _forceRender = true;
                return IntPtr.Zero;
            }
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
        if (_open && _page == 1 && !_chatGripRect.IsEmpty && _chatGripRect.Contains(pt)) return ChatGripHitIndex;
        foreach (var z in _hitZones)
        {
            if (z.Bounds.Contains(pt)) return z.Index;
        }
        return -1;
    }

    private static void UpdateResizeDrag()
    {
        if (!GetCursorPos(out var cp)) return;
        var dy = (cp.y - _resizeStartScreenY) / Math.Max(0.5, _scale);
        var next = Math.Clamp(_resizeStartHeight + dy, ChatMinHeight, ChatMaxHeight);
        SetChatHeight(next);
        _tgtH = next;
        _curH = next;
        _velH = 0;
        ShellSpring.Height.Snap(next);
        _forceRender = true;
    }

    private static void UpdateDrag()
    {
        if (!GetCursorPos(out var cp)) return;
        var dx = cp.x - _dragStartScreenX;
        var dy = cp.y - _dragStartScreenY;
        if (!_dragMoved)
        {
            if (Math.Abs(dx) < 6 * _scale && Math.Abs(dy) < 6 * _scale) return;
            _dragMoved = true;
        }
        var mon = MonitorFromPoint(cp, MonitorDefaultToNearest);
        if (mon == IntPtr.Zero) mon = MonitorFromWindow(GetForegroundWindow(), MonitorDefaultToNearest);
        if (mon != IntPtr.Zero) _activeMonitor = mon;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        int monX = 0, monY = 0, monW = Math.Max(640, GetSystemMetrics(0));
        int workX = 0, workY = 0, workW = monW, workH = Math.Max(480, GetSystemMetrics(1));
        if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
        {
            monX = mi.rcMonitor.Left;
            monY = mi.rcMonitor.Top;
            monW = Math.Max(640, mi.rcMonitor.Right - mi.rcMonitor.Left);
            workX = mi.rcWork.Left;
            workY = mi.rcWork.Top;
            workW = Math.Max(640, mi.rcWork.Right - mi.rcWork.Left);
            workH = Math.Max(480, mi.rcWork.Bottom - mi.rcWork.Top);
        }

        var pillW = _curW * _scale;
        var pillH = _curH * _scale;
        var availW = Math.Max(1.0, workW - pillW);
        var availH = Math.Max(1.0, workH - pillH);

        if (!_dragStartDetached && !_detached && dy > 36 * _scale)
        {
            _detached = true;
            var startPillX = monX + (monW - pillW) / 2.0 + _dragStartOffsetDip * _scale;
            var startPillY = monY + (_notchShape == "Island" ? 8.0 * _scale : 0.0);
            _dragStartXFrac = Math.Clamp((startPillX - workX) / availW, 0.0, 1.0);
            _dragStartYFrac = Math.Clamp((startPillY - workY) / availH, 0.0, 1.0);
        }

        if (_detached)
        {
            var nextXFrac = Math.Clamp(_dragStartXFrac + dx / availW, 0.0, 1.0);
            var nextYFrac = Math.Clamp(_dragStartYFrac + dy / availH, 0.0, 1.0);
            if (Math.Abs(nextXFrac - _detachedXFrac) > 0.0005 || Math.Abs(nextYFrac - _detachedYFrac) > 0.0005)
            {
                _detachedXFrac = nextXFrac;
                _detachedYFrac = nextYFrac;
                _forceRender = true;
            }
            return;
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
        d.Detached = _detached;
        d.DetachedXFrac = _detachedXFrac;
        d.DetachedYFrac = _detachedYFrac;
        NotchTaskStore.Save(d);
    }

    /// <summary>
    /// Resolves the display monitor under the cursor (via GetCursorPos + MonitorFromPoint)
    /// unless the notch is detached/pinned, and latches it as the active display.
    /// </summary>
    internal static IntPtr FollowCursorDisplay()
    {
        if (_detached)
        {
            if (_activeMonitor != IntPtr.Zero) return _activeMonitor;
            var pinnedMon = _hwnd != IntPtr.Zero
                ? MonitorFromWindow(_hwnd, MonitorDefaultToNearest)
                : MonitorFromWindow(GetForegroundWindow(), MonitorDefaultToNearest);
            if (pinnedMon != IntPtr.Zero) _activeMonitor = pinnedMon;
            return pinnedMon;
        }

        var mon = IntPtr.Zero;
        if (GetCursorPos(out var cur))
        {
            mon = MonitorFromPoint(cur, MonitorDefaultToNearest);
        }
        if (mon == IntPtr.Zero)
        {
            mon = MonitorFromWindow(GetForegroundWindow(), MonitorDefaultToNearest);
        }
        if (mon != IntPtr.Zero && mon != _activeMonitor)
        {
            _activeMonitor = mon;
            _forceRender = true;
        }
        return mon;
    }

    private static double GetMonitorScale(IntPtr mon)
    {
        if (mon != IntPtr.Zero)
        {
            try
            {
                if (GetDpiForMonitor(mon, 0, out var dpiX, out _) == 0 && dpiX > 0)
                    return dpiX / 96.0;
            }
            catch { }
        }
        var winDpi = _hwnd != IntPtr.Zero ? GetDpiForWindow(_hwnd) : 96u;
        return winDpi > 0 ? winDpi / 96.0 : 1.0;
    }

    private static void RenderFrame()
    {
        if (_hwnd == IntPtr.Zero) return;
        var mon = _activeMonitor != IntPtr.Zero ? _activeMonitor : FollowCursorDisplay();
        if (mon == IntPtr.Zero) mon = MonitorFromWindow(GetForegroundWindow(), MonitorDefaultToNearest);
        _scale = GetMonitorScale(mon);

        var s = (float)_scale;
        var pillW = (float)(_curW * _scale);
        var pillH = (float)(_curH * _scale);
        var pad = ShadowPad * s;
        var winW = Math.Max(32, (int)Math.Ceiling(pillW + pad * 2));
        var winH = Math.Max(32, (int)Math.Ceiling(pillH + pad * 2));

        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        int monX = 0, monY = 0, monW = GetSystemMetrics(0);
        int workX = 0, workY = 0, workW = monW, workH = Math.Max(480, GetSystemMetrics(1));
        if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
        {
            monX = mi.rcMonitor.Left;
            monY = mi.rcMonitor.Top;
            monW = Math.Max(640, mi.rcMonitor.Right - mi.rcMonitor.Left);
            workX = mi.rcWork.Left;
            workY = mi.rcWork.Top;
            workW = Math.Max(640, mi.rcWork.Right - mi.rcWork.Left);
            workH = Math.Max(480, mi.rcWork.Bottom - mi.rcWork.Top);
        }
        int winX, winY;
        if (_detached)
        {
            var pillLeft = workX + (float)(Math.Clamp(_detachedXFrac, 0.0, 1.0) * Math.Max(0f, workW - pillW));
            var pillTop = workY + (float)(Math.Clamp(_detachedYFrac, 0.0, 1.0) * Math.Max(0f, workH - pillH));
            winX = (int)Math.Round(pillLeft - pad);
            winY = (int)Math.Round(pillTop - pad);
        }
        else
        {
            var offsetPx = (int)Math.Round(_horizontalOffsetDip * _scale);
            winX = monX + (monW - winW) / 2 + offsetPx;
            winX = Math.Clamp(winX, monX - (int)pad, monX + monW - winW + (int)pad);
            winY = _notchShape == "Island"
                ? monY + (int)Math.Round(8 * s - pad)
                : monY - (int)Math.Round(pad); // Flush at top edge!
        }

        _hitZones.Clear();

        if (!EnsureDibBuffer(winW, winH) || _dibGraphics == null) return;
        var g = _dibGraphics;
        g.Clear(Color.Transparent);

        var now = Environment.TickCount64;
        var accent = CurrentAccent();
        var rect = new RectangleF(pad, pad, pillW, pillH);
        var hasBody = _voiceActive && _body.Length > 0 && rect.Height > 54f * s;
        var useIsland = _detached || _notchShape == "Island";
        // Two-radius bowtie: top corners stay pinched by the screen edge,
        // bottom corners carry the panel weight. Radius morphs with the shell.
        var openFrac = Math.Clamp((_curW - 160.0) / 360.0, 0.0, 1.0);
        var topR = (6f + 13f * (float)openFrac) * s;
        var bottomR = Math.Min(pillH - 1f * s, (14f + 10f * (float)openFrac) * s);
        var radius = _open ? 24f * s : (hasBody ? 24f * s : bottomR);

        GraphicsPath BuildPillPath(RectangleF bounds, float tr, float br)
            => useIsland ? RoundedRect(bounds, Math.Min(bounds.Height / 2f, br)) : TopFlushNotchPath(bounds, tr, br);

        // Shadow is a focus signal only: none at rest, soft when open/hovered.
        // Nixi builds it from layered faint blacks, deeper as the notch opens.
        var focused = _open || _hoverIndex >= 0;
        if (focused)
        {
            if (IsNixi)
            {
                var layers = _open ? 5 : 3;
                for (var i = layers; i >= 1; i--)
                {
                    var spread = i * 5.0f * s;
                    var sRect = new RectangleF(rect.X - spread * 0.45f, rect.Y + 2f * s,
                        rect.Width + spread * 0.9f, rect.Height + spread * 0.85f);
                    using var sPath = BuildPillPath(sRect, topR + spread * 0.3f, bottomR + spread * 0.3f);
                    using var sBrush = new SolidBrush(Color.FromArgb(16 + (layers - i) * 6, 0, 0, 0));
                    g.FillPath(sBrush, sPath);
                }
            }
            else
            {
                var spread = 6.0f * s;
                var sRect = new RectangleF(rect.X - spread * 0.5f, rect.Y + 2f * s, rect.Width + spread, rect.Height + spread * 0.8f);
                using var sPath = BuildPillPath(sRect, topR + spread * 0.25f, bottomR + spread * 0.25f);
                using var sBrush = new SolidBrush(Color.FromArgb(120, 0, 0, 0));
                g.FillPath(sBrush, sPath);
            }
        }

        // Terminal: matte #0A0A0B. Nixi: pure black pill with a 1px hairline.
        using var pillPath = BuildPillPath(rect, topR, bottomR);
        var isGlass = string.Equals(_notchMaterial, "Glass", StringComparison.OrdinalIgnoreCase);
        var fillColor = isGlass
            ? Color.FromArgb(214, IsNixi ? 24 : 18, IsNixi ? 24 : 18, IsNixi ? 28 : 20)
            : VcSurface;
        using (var bgBrush = new SolidBrush(fillColor))
        {
            g.FillPath(bgBrush, pillPath);
        }
        // Nixi follows the iOS card rule (flat black surface, no gradients or
        // glow behind content); Terminal keeps the album-art tinted backdrop.
        if (!IsNixi && (HasTrack || HasMusic) && (_open && _page == 1 || _lyricsStripPinned))
        {
            if (_skSurface != null)
            {
                g.Flush();
                var canvas = _skSurface.Canvas;
                canvas.Save();
                var skRect = new SKRect(rect.X, rect.Y, rect.Right, rect.Bottom);
                using var clipRr = new SKRoundRect(skRect, radius, radius);
                canvas.ClipRoundRect(clipRr, SKClipOperation.Intersect, antialias: true);
                SkiaLyricsRenderer.DrawAlbumBackdrop(canvas, skRect, _musicTintColor, s);
                canvas.Restore();
                canvas.Flush();
            }
        }
        // Hairline outline stays visible at rest (#2A2A2E), lifts slightly on focus.
        using (var rimPen = new Pen(IsNixi
            ? (focused ? Color.FromArgb(255, 66, 66, 70) : Color.FromArgb(255, 44, 44, 46))
            : (focused ? Color.FromArgb(255, 56, 56, 62) : Color.FromArgb(255, 40, 40, 44)), 1.0f * s))
        {
            g.DrawPath(rimPen, pillPath);
        }
        DrawWorkingSweep(g, pillPath, rect, s, accent);
        if (isGlass)
        {
            var specSave = g.Save();
            g.SetClip(pillPath, CombineMode.Intersect);
            var inset = useIsland ? radius * 0.35f : 0f;
            using (var specPen = new Pen(Color.FromArgb(38, 255, 255, 255), 1.0f * s))
            {
                g.DrawLine(specPen, rect.Left + inset, rect.Top + 1.0f * s, rect.Right - inset, rect.Top + 1.0f * s);
            }
            g.Restore(specSave);
        }

        // Bottom progress: notification linger OR resting countdown
        var progressSave = g.Save();
        g.SetClip(pillPath, CombineMode.Intersect);
        if (_voiceActive && _lingerUntilTick > 0 && _lingerTotalMs > 0)
        {
            var remFrac = (float)Math.Clamp((_lingerUntilTick - now) / (double)_lingerTotalMs, 0, 1);
            var barColor = _hudState == HudState.Error
                ? Color.FromArgb(235, VcError.R, VcError.G, VcError.B)
                : (_hudState == HudState.NeedsPermission
                    ? Color.FromArgb(235, VcWarn.R, VcWarn.G, VcWarn.B)
                    : VcAccent);
            var track = new RectangleF(rect.X + 22f * s, rect.Bottom - 5.5f * s, rect.Width - 44f * s, 2.6f * s);
            FillRounded(g, track, 1.3f * s, VcHairline);
            if (remFrac > 0.01f)
            {
                FillRounded(g, new RectangleF(track.X, track.Y, track.Width * remFrac, track.Height), 1.3f * s, barColor);
            }
        }
        else if (!_voiceActive && !_open && !HasMusic && _timerEndTick > now && _timerTotalMs > 0)
        {
            var remFrac = (float)Math.Clamp((_timerEndTick - now) / (double)_timerTotalMs, 0, 1);
            var track = new RectangleF(rect.X + 18f * s, rect.Bottom - 5f * s, rect.Width - 36f * s, 2.4f * s);
            FillRounded(g, track, 1.2f * s, VcHairline);
            FillRounded(g, new RectangleF(track.X, track.Y, Math.Max(2f * s, track.Width * remFrac), track.Height), 1.2f * s, VcAccent);
        }
        g.Restore(progressSave);

        // Content (clipped to capsule, entering with a gentle settle)
        var contentOffset = (1.0 - EaseOutCubic((float)Math.Clamp(_contentFade, 0, 1))) * 7.0 * s;
        var contentSave = g.Save();
        g.SetClip(pillPath, CombineMode.Intersect);
        if (contentOffset > 0.05f) g.TranslateTransform(0, (float)contentOffset);
        if (_skSurface != null)
        {
            g.Flush();
            var skCanvas = _skSurface.Canvas;
            skCanvas.Save();
            using var contentClip = new SKRoundRect(new SKRect(rect.X, rect.Y, rect.Right, rect.Bottom), radius, radius);
            skCanvas.ClipRoundRect(contentClip, SKClipOperation.Intersect, antialias: true);
            if (contentOffset > 0.05f) skCanvas.Translate(0, (float)contentOffset);
        }
        if (_teleprompterActive && pillW > 380 * s)
        {
            DrawTeleprompterContent(g, rect, s);
        }
        else if (_open && !_voiceActive && pillW > 380 * s && pillH > 110 * s)
        {
            DrawOpenNotchContent(g, rect, s);
        }
        else
        {
            DrawCompactOrVoiceContent(g, rect, s);
        }
        if (_skSurface != null)
        {
            _skSurface.Canvas.Restore();
            _skSurface.Canvas.Flush();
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
        _skSurface?.Dispose(); _skSurface = null;
        if (_memDc != IntPtr.Zero && _dibOldBmp != IntPtr.Zero) SelectObject(_memDc, _dibOldBmp);
        _dibOldBmp = IntPtr.Zero;
        if (_dibBmp != IntPtr.Zero) { DeleteObject(_dibBmp); _dibBmp = IntPtr.Zero; }
        if (_memDc != IntPtr.Zero) { DeleteDC(_memDc); _memDc = IntPtr.Zero; }

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;
        _memDc = CreateCompatibleDC(screenDc);
        if (_memDc == IntPtr.Zero)
        {
            ReleaseDC(IntPtr.Zero, screenDc);
            return false;
        }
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
        if (_dibBmp == IntPtr.Zero || _dibBits == IntPtr.Zero)
        {
            if (_dibBmp != IntPtr.Zero) { DeleteObject(_dibBmp); _dibBmp = IntPtr.Zero; }
            DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
            _dibOldBmp = IntPtr.Zero;
            _dibBits = IntPtr.Zero;
            return false;
        }

        _dibOldBmp = SelectObject(_memDc, _dibBmp);
        _dibGdiPlus = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, _dibBits);
        _dibGraphics = Graphics.FromImage(_dibGdiPlus);
        _dibGraphics.SmoothingMode = SmoothingMode.AntiAlias;
        _dibGraphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        _dibGraphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var skInfo = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        _skSurface = SKSurface.Create(skInfo, _dibBits, w * 4);
        _dibW = w;
        _dibH = h;
        return true;
    }

    private static void DrawTeleprompterContent(Graphics g, RectangleF rect, float s)
    {
        DrawCaps(g, "TELEPROMPTER  ·  CAPTURE HIDDEN", rect.X + NotchInset * s, rect.Y + 10f * s, rect.Width - 100f * s, 16f * s, s, 8.5f, VcAccent, 1.3f);
        var closeRect = new RectangleF(rect.Right - 74f * s, rect.Y + 8f * s, 54f * s, 22f * s);
        DrawGhostButton(g, closeRect, "Close", 88, s);
        _hitZones.Add(new HitZone(closeRect, StopTeleprompter, 88));
        DrawHairline(g, rect.X + NotchInset * s, rect.Right - NotchInset * s, rect.Y + 34f * s, s);

        var start = Math.Max(0, _teleprompterIndex - 2);
        var end = Math.Min(_teleprompterWords.Length, start + 14);
        var readPart = start < _teleprompterIndex ? string.Join(" ", _teleprompterWords[start.._teleprompterIndex]) + " " : "";
        var upcomingPart = _teleprompterIndex < end ? string.Join(" ", _teleprompterWords[_teleprompterIndex..end]) : "Done!";

        var textRect = new RectangleF(rect.X + NotchInset * s, rect.Y + 42f * s, rect.Width - 40f * s, rect.Height - 54f * s);
        using (var ub = new SolidBrush(VcInk))
        {
            var display = readPart.Length > 0 ? $"> {upcomingPart}" : upcomingPart;
            g.DrawString(display, UiText(12.5f, s, bold: true), ub, textRect, SfLeftCenter);
        }
    }

    private static void DrawOpenNotchContent(Graphics g, RectangleF rect, float s)
    {
        var now = Environment.TickCount64;
        var accent = CurrentAccent();

        // Top-Left: flat tab strip with a coral underline on the active mode
        // (the reference notch's SAY / TYPE treatment).
        string[] modes = { "Command", "Dictate", "Write" };
        var segX = rect.X + NotchInset * s;
        var topY = rect.Y + 9f * s;
        var segW = 228f * s;
        var segH = 26f * s;
        var activeMode = ModeIndex(_coreMode);
        var chipW = segW / 3f;

        // BoardUI/affectUI SegmentedControl pill track + sliding active pill
        var segTrack = new RectangleF(segX, topY, segW, segH);
        FillRounded(g, segTrack, segH / 2f, VcRaised);
        StrokeRounded(g, segTrack, segH / 2f, VcHairline, 1f * s);
        var thumbRect = new RectangleF(segX + (float)_segThumb * chipW + 2f * s, topY + 2f * s, chipW - 4f * s, segH - 4f * s);
        FillRounded(g, thumbRect, (segH - 4f * s) / 2f, VcAccent);

        for (var i = 0; i < 3; i++)
        {
            var hitRect = new RectangleF(segX + i * chipW, topY, chipW, segH);
            var active = i == activeMode;
            DrawCaps(g, modes[i], segX + i * chipW, topY, chipW, segH, s,
                7.8f, active ? Color.White : VcMuted, 0.9f, center: true);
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
                FillRounded(g, iRect, NotchControlR * s, VcRaised);
                StrokeRounded(g, iRect, NotchControlR * s, VcAccent, 1f * s);
            }
            DrawToolbarIcon(g, iRect, i, _hoverIndex == idx || _pressedIndex == idx ? 255 : 150, s);
            var captured = i;
            _hitZones.Add(new HitZone(iRect, () =>
            {
                if (captured == 0) SetPage(_page == 1 ? 0 : 1);
                else if (captured == 1) SetPage(_page == 2 ? 0 : 2);
                else if (captured == 2) SetPage(_page == 3 ? 0 : 3);
                else { _openedByHover = false; ToggleOpen(); }
                _forceRender = true;
            }, idx));
        }

        var clockRight = rightX - 4f * (iconSz + iconGap) + iconGap - 12f * s;
        var clockLeft = clockRight - 108f * s;
        using (var tb = new SolidBrush(VcInk))
        {
            g.DrawString(DateTime.Now.ToString("HH:mm"), UiText(10.5f, s, bold: true), tb,
                new RectangleF(clockLeft, topY + 1f * s, 108f * s, 15f * s), SfFarCenter);
        }
        using (var db = new SolidBrush(VcMuted))
        {
            g.DrawString(DateTime.Now.ToString("ddd d MMM").ToUpperInvariant(), UiText(8f, s), db,
                new RectangleF(clockLeft, topY + 15f * s, 108f * s, 14f * s), SfFarCenter);
        }

        // Hairline separator: defines the header without a decorative border.
        DrawHairline(g, rect.X + NotchInset * s, rect.Right - NotchInset * s, topY + segH + 7f * s, s);

        // Every page uses the same 20px grid and 49px header offset.
        var cardY = rect.Y + 49f * s;

        switch (_page)
        {
            case 1: DrawChatV2Page(g, rect, s, now, accent, cardY); break;
            case 2: DrawJobsV2Page(g, rect, s, now, accent, cardY); break;
            case 3: DrawSettingsV2Page(g, rect, s, now, accent, cardY); break;
            default: DrawHomeV2Page(g, rect, s, now, accent, cardY); break;
        }

        DrawPageDots(g, rect, s);

        if (_popupUntilTick > now && string.Equals(_popupKind, "hint", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(_popupTitle))
        {
            var hintW = Math.Min(rect.Width - 40f * s, 280f * s);
            var hintH = 24f * s;
            var hintRect = new RectangleF(rect.X + (rect.Width - hintW) / 2f, rect.Bottom - 42f * s, hintW, hintH);
            FillRounded(g, hintRect, NotchControlR * s, VcRaised);
            StrokeRounded(g, hintRect, NotchControlR * s, VcHairline, 1f * s);
            DrawCaps(g, _popupTitle, hintRect.X + 8f * s, hintRect.Y, hintRect.Width - 16f * s, hintRect.Height, s, 8f, VcInk, 0.8f, center: true);
        }
    }

    private static void DrawHomeV2Page(Graphics g, RectangleF rect, float s, long now, Color accent, float cardY)
    {
        var panelLeft = rect.X + NotchInset * s;
        var panelRight = rect.Right - NotchInset * s;
        var av = DrawAvatarTile(g, panelLeft, cardY + 4f * s, s);
        _hitZones.Add(new HitZone(new RectangleF(av.X - 4f * s, av.Y - 4f * s, av.Width + 8f * s, av.Height + 8f * s), OnMascotBoop, 80));

        var hour = DateTime.Now.Hour;
        var greeting = hour < 12 ? "Good morning" : (hour < 17 ? "Good afternoon" : "Good evening");
        var headline = _timerEndTick > now ? $"Timer · {FormatClockMs(_timerEndTick - now)}" : greeting;
        var rowX = av.Right + 14f * s;
        DrawCaps(g, $"VOXCLICK · {_coreMode}", rowX, cardY + 2f * s, 260f * s, 14f * s, s, 8f, VcMuted, 1.3f);
        using (var hb = new SolidBrush(VcInk))
        {
            g.DrawString(headline, UiText(12.5f, s, bold: true), hb,
                new RectangleF(rowX, cardY + 16f * s, 280f * s, 20f * s), SfLeftCenter);
        }

        // Right-aligned status pill (PRIVATE when Blackout, ACTIVE/READY otherwise)
        var status = _blackout ? "PRIVATE" : (_voiceActive ? "ACTIVE" : "READY");
        var statusColor = _blackout ? VcSuccess : (_voiceActive ? accent : VcAccent);
        var statusW = Math.Max(66f * s, g.MeasureString(status, UiText(8f, s)).Width + 18f * s);
        var statusRect = new RectangleF(panelRight - statusW, cardY + 10f * s, statusW, 18f * s);
        FillRounded(g, statusRect, 9f * s, Color.FromArgb(26, statusColor.R, statusColor.G, statusColor.B));
        FillRounded(g, new RectangleF(statusRect.X + 7f * s, statusRect.Y + 6f * s, 6f * s, 6f * s), 3f * s, statusColor);
        DrawCaps(g, status, statusRect.X + 16f * s, statusRect.Y, statusRect.Width - 18f * s, statusRect.Height, s, 7.6f, statusColor, 1.1f);

        // Middle context card: Morning summary or live Music mini-bar (Alcove style)
        var cardTop = cardY + 52f * s;
        var midH = 54f * s;
        var midRect = new RectangleF(panelLeft, cardTop, panelRight - panelLeft, midH);
        FillRounded(g, midRect, 12f * s, VcRaised);
        StrokeRounded(g, midRect, 12f * s, VcHairline, 1f * s);

        if (HasMusic)
        {
            var playBtn = new RectangleF(midRect.Right - 66f * s, midRect.Y + 13f * s, 28f * s, 28f * s);
            var nextBtn = new RectangleF(midRect.Right - 34f * s, midRect.Y + 13f * s, 26f * s, 28f * s);
            DrawGhostButton(g, playBtn, _musicPlaying ? "❚❚" : "▶", 61, s);
            DrawGhostButton(g, nextBtn, "»", 62, s);
            _hitZones.Add(new HitZone(playBtn, () => SendMediaKey(0xB3), 61)); // VK_MEDIA_PLAY_PAUSE
            _hitZones.Add(new HitZone(nextBtn, () => SendMediaKey(0xB0), 62)); // VK_MEDIA_NEXT_TRACK

            var trackW = Math.Max(40f, playBtn.X - midRect.X - 18f * s);
            using (var tb = new SolidBrush(VcInk))
                g.DrawString(_trackTitle, UiText(10f, s, bold: true), tb, new RectangleF(midRect.X + 12f * s, midRect.Y + 8f * s, trackW, 18f * s), SfLeftCenter);
            using (var ab = new SolidBrush(VcMuted))
                g.DrawString(string.IsNullOrWhiteSpace(_musicArtist) ? "Now Playing" : _musicArtist, UiText(8.8f, s), ab, new RectangleF(midRect.X + 12f * s, midRect.Y + 27f * s, trackW, 16f * s), SfLeftCenter);
        }
        else
        {
            string summary;
            lock (HomeGate) { summary = _homeSummaryTasks; }
            if (string.IsNullOrWhiteSpace(summary)) summary = "All caught up · Hold Ctrl+Space to speak";
            DrawCaps(g, "TODAY", midRect.X + 12f * s, midRect.Y + 7f * s, 120f * s, 13f * s, s, 7.5f, VcMuted, 1.2f);
            using (var sb = new SolidBrush(VcInk))
                g.DrawString(summary, UiText(10f, s, bold: true), sb, new RectangleF(midRect.X + 12f * s, midRect.Y + 23f * s, midRect.Width - 24f * s, 22f * s), SfLeftCenter);
        }

        // Bottom 3 quick starter actions
        var actionY = cardTop + midH + 12f * s;
        var btnH = 32f * s;
        var gap = 8f * s;
        var btnW = (panelRight - panelLeft - gap * 2f) / 3f;
        string[] labels = { "Ask Screen", "Open Workspace", $"Mode: {_coreMode}" };
        for (var a = 0; a < 3; a++)
        {
            var abRect = new RectangleF(panelLeft + a * (btnW + gap), actionY, btnW, btnH);
            var aIdx = 30 + a;
            DrawGhostButton(g, abRect, labels[a], aIdx, s, primary: a == 1);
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
                else if (cap == 1) OpenComposer();
                else CycleCoreMode();
                _forceRender = true;
            }, aIdx));
        }
    }

    private static void DrawChatV2Page(Graphics g, RectangleF rect, float s, long now, Color accent, float cardY)
    {
        var panelLeft = rect.X + NotchInset * s;
        var panelRight = rect.Right - NotchInset * s;
        var fullW = panelRight - panelLeft;

        DrawSectionHeader(g, "Chat & Voice", $"Mode: {_coreMode} · Hold Ctrl+Space to talk", panelLeft, cardY + 2f * s, fullW - 128f * s, s);
        var wsBtn = new RectangleF(panelRight - 122f * s, cardY + 4f * s, 122f * s, 28f * s);
        DrawGhostButton(g, wsBtn, "Open Workspace", 63, s, primary: true);
        _hitZones.Add(new HitZone(wsBtn, OpenComposer, 63));

        DrawHairline(g, panelLeft, panelRight, cardY + 42f * s, s);

        // affectUI-style phase pill + latest transcript card
        var phaseLabel = _hudState switch
        {
            HudState.Listening => "Listening…",
            HudState.Thinking => "Thinking…",
            HudState.Acting => "Acting on screen…",
            HudState.Done => "Done",
            HudState.Error => "Error",
            HudState.NeedsPermission => "Approval needed",
            _ => "Ready",
        };
        var msgTop = cardY + 50f * s;
        var hasTool = !string.IsNullOrWhiteSpace(_lastToolName) && (now - _lastToolAtMs) < 120000;
        var msgH = hasTool ? 64f * s : 96f * s;
        var msgRect = new RectangleF(panelLeft, msgTop, fullW, msgH);
        FillRounded(g, msgRect, 12f * s, VcRaised);
        StrokeRounded(g, msgRect, 12f * s, VcHairline, 1f * s);
        FillRounded(g, new RectangleF(msgRect.X + 12f * s, msgRect.Y + 12f * s, 7f * s, 7f * s), 3.5f * s, accent);
        DrawCaps(g, phaseLabel, msgRect.X + 24f * s, msgRect.Y + 8f * s, msgRect.Width - 36f * s, 15f * s, s, 8f, accent, 1.0f);

        var bodyText = string.IsNullOrWhiteSpace(_label)
            ? "Say a command, or click Open Studio for full chat, PDFs, Excel, and 3D lessons."
            : _label;
        using (var tb = new SolidBrush(VcInk))
            g.DrawString(bodyText, UiText(10f, s), tb, new RectangleF(msgRect.X + 12f * s, msgRect.Y + 26f * s, msgRect.Width - 24f * s, msgRect.Height - 32f * s), SfLeftCenter);

        var bottomAnchor = msgRect.Bottom;
        if (hasTool)
        {
            var toolRect = new RectangleF(panelLeft, msgRect.Bottom + 6f * s, fullW, 28f * s);
            var toolDot = _lastToolError ? VcError : (_lastToolDone ? VcSuccess : accent);
            FillRounded(g, toolRect, 8f * s, VcRaised);
            StrokeRounded(g, toolRect, 8f * s, VcHairline, 1f * s);
            FillRounded(g, new RectangleF(toolRect.X + 10f * s, toolRect.Y + 10.5f * s, 7f * s, 7f * s), 3.5f * s, toolDot);
            using (var nb = new SolidBrush(VcInk))
                g.DrawString(_lastToolName, UiText(9f, s, bold: true), nb, new RectangleF(toolRect.X + 22f * s, toolRect.Y, 130f * s, toolRect.Height), SfLeftCenter);
            using (var db = new SolidBrush(VcMuted))
                g.DrawString(string.IsNullOrWhiteSpace(_lastToolDetail) ? (_lastToolDone ? "completed" : "running…") : _lastToolDetail,
                    UiText(8.5f, s), db, new RectangleF(toolRect.X + 154f * s, toolRect.Y, toolRect.Width - 164f * s, toolRect.Height), SfLeftCenter);
            bottomAnchor = toolRect.Bottom;
        }

        var btnY = bottomAnchor + 10f * s;
        var btnH = 30f * s;
        var gap = 8f * s;
        var btnW = (fullW - gap) / 2f;
        var askRect = new RectangleF(panelLeft, btnY, btnW, btnH);
        var modeRect = new RectangleF(panelLeft + btnW + gap, btnY, btnW, btnH);
        DrawGhostButton(g, askRect, "Ask Screen Area", 64, s);
        DrawGhostButton(g, modeRect, $"Switch Mode ({_coreMode})", 65, s);
        _hitZones.Add(new HitZone(askRect, () =>
        {
            _openedByHover = false;
            ToggleOpen();
            if (_onAskArea != null) _onAskArea();
            else { try { _ = new AreaSnipOverlay((_, _) => { }); } catch { } }
        }, 64));
        _hitZones.Add(new HitZone(modeRect, CycleCoreMode, 65));
    }

    private static void DrawJobsV2Page(Graphics g, RectangleF rect, float s, long now, Color accent, float cardY)
    {
        var panelLeft = rect.X + NotchInset * s;
        var panelRight = rect.Right - NotchInset * s;
        var fullW = panelRight - panelLeft;

        DrawSectionHeader(g, "Background Jobs", "Autonomous tasks & outputs", panelLeft, cardY + 2f * s, fullW - 86f * s, s);
        var refBtn = new RectangleF(panelRight - 78f * s, cardY + 4f * s, 78f * s, 26f * s);
        DrawGhostButton(g, refBtn, "Refresh", 66, s);
        _hitZones.Add(new HitZone(refBtn, () => { BeginLoadJobs(); _forceRender = true; }, 66));

        DrawHairline(g, panelLeft, panelRight, cardY + 42f * s, s);

        List<JobWorkspaceEntry> snapshot;
        lock (JobsGate) { snapshot = new List<JobWorkspaceEntry>(_jobs); }

        var rowTop = cardY + 50f * s;
        var rowH = 38f * s;
        var rowGap = 7f * s;

        if (snapshot.Count == 0)
        {
            var emptyRect = new RectangleF(panelLeft, rowTop, fullW, 64f * s);
            FillRounded(g, emptyRect, 12f * s, VcRaised);
            StrokeRounded(g, emptyRect, 12f * s, VcHairline, 1f * s);
            using var eb = new SolidBrush(VcMuted);
            g.DrawString("No background jobs yet. Say \"find 5 jobs and export Excel\" or start one in Workspace.",
                UiText(9.5f, s), eb, new RectangleF(emptyRect.X + 12f * s, emptyRect.Y + 8f * s, emptyRect.Width - 24f * s, emptyRect.Height - 16f * s), SfLeftCenter);
            return;
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var maxRows = Math.Min(3, snapshot.Count);
        for (var i = 0; i < maxRows; i++)
        {
            var job = snapshot[i];
            var row = new RectangleF(panelLeft, rowTop + i * (rowH + rowGap), fullW, rowH);
            var dotColor = job.Status switch
            {
                "done" or "completed" => VcSuccess,
                "failed" or "error" => VcError,
                _ => accent,
            };
            DrawFlatRow(g, row, dotColor, s);

            var openRect = new RectangleF(row.Right - 58f * s, row.Y + (row.Height - 24f * s) / 2f, 50f * s, 24f * s);
            var idx = 90 + i;
            DrawGhostButton(g, openRect, "Open", idx, s);
            var captured = job;
            _hitZones.Add(new HitZone(openRect, () =>
            {
                var target = !string.IsNullOrWhiteSpace(captured.ReportPath) && File.Exists(captured.ReportPath)
                    ? captured.ReportPath
                    : captured.FolderPath;
                if (!string.IsNullOrWhiteSpace(target))
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
                }
            }, idx));

            var rel = FormatRelativeTime(job.UpdatedAt, nowUtc);
            var titleX = row.X + 24f * s;
            var titleW = Math.Max(40f, openRect.X - titleX - 8f * s);
            using (var pb = new SolidBrush(VcInk))
                g.DrawString(string.IsNullOrWhiteSpace(job.Title) ? job.FolderName : job.Title, UiText(9.8f, s, bold: true), pb,
                    new RectangleF(titleX, row.Y + 4f * s, titleW, 15f * s), SfLeftCenter);
            using (var db = new SolidBrush(VcMuted))
                g.DrawString($"{job.Status} · {rel}", UiText(8.5f, s), db,
                    new RectangleF(titleX, row.Y + 19f * s, titleW, 13f * s), SfLeftCenter);
        }
    }

    private static void DrawSettingsV2Page(Graphics g, RectangleF rect, float s, long now, Color accent, float cardY)
    {
        var panelLeft = rect.X + NotchInset * s;
        var panelRight = rect.Right - NotchInset * s;
        var fullW = panelRight - panelLeft;
        var state = CurrentAppState();

        DrawSectionHeader(g, "Quick Settings", "Live in-notch controls", panelLeft, cardY + 2f * s, fullW - 114f * s, s);
        var allBtn = new RectangleF(panelRight - 108f * s, cardY + 4f * s, 108f * s, 26f * s);
        DrawGhostButton(g, allBtn, "All Settings →", 67, s, primary: true);
        _hitZones.Add(new HitZone(allBtn, () =>
        {
            _openedByHover = false;
            ToggleOpen();
            if (state != null && Microsoft.UI.Xaml.Application.Current is App app)
                app.GetOrCreateWindow("settings", () => new UI.SettingsWindow(state));
        }, 67));

        DrawHairline(g, panelLeft, panelRight, cardY + 42f * s, s);

        var style = (state?.VoiceStyle ?? _localVoiceStyle ?? "").Trim();
        var styleLabel = string.IsNullOrEmpty(style) ? "Default" : char.ToUpperInvariant(style[0]) + style[1..];
        var voiceOn = state?.VoiceOn ?? _localVoiceReplies;
        var blackoutOn = state?.Blackout ?? _blackout;
        var captureApp = string.Equals(state?.CaptureMode ?? _localCaptureMode, "app", StringComparison.OrdinalIgnoreCase);
        var themeLabel = IsNixi ? "Nixi" : "Terminal";

        var items = new (string Label, Action OnClick, bool Highlight)[]
        {
            ($"Style: {styleLabel}", CycleVoiceStyle, false),
            ($"Blackout: {(blackoutOn ? "PRIVATE" : "OFF")}", ToggleBlackout, blackoutOn),
            ($"Voice: {(voiceOn ? "ON" : "OFF")}", ToggleVoiceReplies, voiceOn),
            ($"Capture: {(captureApp ? "Single App" : "Full")}", ToggleCaptureMode, captureApp),
            ($"Theme: {themeLabel}", CycleTheme, false),
            ("Open Workspace", OpenComposer, false),
        };

        var gapX = 8f * s;
        var gapY = 8f * s;
        var colW = (fullW - gapX) / 2f;
        var rowH = 34f * s;
        var startY = cardY + 52f * s;

        for (var i = 0; i < items.Length; i++)
        {
            var col = i % 2;
            var row = i / 2;
            var r = new RectangleF(panelLeft + col * (colW + gapX), startY + row * (rowH + gapY), colW, rowH);
            var idx = 100 + i;
            DrawGhostButton(g, r, items[i].Label, idx, s, primary: items[i].Highlight);
            _hitZones.Add(new HitZone(r, items[i].OnClick, idx));
        }
    }

    private static void DrawActionsPage(Graphics g, RectangleF rect, float s, long now, Color accent, float cardY)
    {
        var panelLeft = rect.X + NotchInset * s;
        var panelRight = rect.Right - NotchInset * s;
        var av = DrawAvatarTile(g, panelLeft, cardY + 6f * s, s);
        _hitZones.Add(new HitZone(new RectangleF(av.X - 4f * s, av.Y - 4f * s, av.Width + 8f * s, av.Height + 8f * s), OnMascotBoop, 80));

        var hour = DateTime.Now.Hour;
        var greeting = hour < 12 ? "Good morning" : (hour < 17 ? "Good afternoon" : "Good evening");
        var headline = _timerEndTick > now ? $"Timer · {FormatClockMs(_timerEndTick - now)}" : greeting;
        var rowX = av.Right + 14f * s;
        DrawCaps(g, $"VOXCLICK · {_coreMode}", rowX, cardY + 3f * s, 320f * s, 14f * s, s, 8f, VcMuted, 1.4f);
        using (var hb = new SolidBrush(VcInk))
        {
            g.DrawString(headline, UiText(12.5f, s, bold: true), hb,
                new RectangleF(rowX, cardY + 17f * s, 320f * s, 20f * s), SfLeftCenter);
        }
        DrawCaps(g, "HOLD CTRL + SPACE TO TALK", rowX, cardY + 40f * s, 320f * s, 14f * s, s, 7.8f, VcMuted, 0.9f);

        // Right-aligned live status: a small coral square plus tracked label.
        var status = _voiceActive ? "ACTIVE" : "READY";
        var statusFont = UiText(8f, s);
        var statusW = Math.Max(64f * s, g.MeasureString(status, statusFont).Width + 16f * s);
        var statusRect = new RectangleF(panelRight - statusW, cardY + 12f * s, statusW, 16f * s);
        FillRounded(g, new RectangleF(statusRect.X, statusRect.Y + 5f * s, 6f * s, 6f * s), 1f * s, VcAccent);
        DrawCaps(g, status, statusRect.X + 11f * s, statusRect.Y, statusRect.Width - 11f * s, statusRect.Height, s, 8f, VcMuted, 1.2f);

        DrawHairline(g, panelLeft, panelRight, cardY + 57f * s, s);

        var actionY = cardY + 66f * s;
        var btnH = 32f * s;
        string[] actions = { "Ask Screen", "Open Workspace", _coreMode.Equals("Dictate", StringComparison.OrdinalIgnoreCase) ? $"Style: {_dictationStyle}" : "Recent" };
        var rects = new[]
        {
            new RectangleF(panelLeft, actionY, 114f * s, btnH),
            new RectangleF(panelRight - 158f * s, actionY, 158f * s, btnH),
            new RectangleF(panelLeft + 122f * s, actionY, 120f * s, btnH),
        };

        for (var a = 0; a < 3; a++)
        {
            var abRect = rects[a];
            var aIdx = 30 + a;
            DrawGhostButton(g, abRect, actions[a], aIdx, s, primary: a == 1);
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
                    _dictationStyle = _dictationStyle switch
                    {
                        "Clean" => "Polished",
                        "Polished" => "Exact",
                        _ => "Clean"
                    };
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


    private static void DrawNowPlayingPage(Graphics g, RectangleF rect, float s, long now, Color accent, float cardY)
    {
        var panelLeft = rect.X + NotchInset * s;
        var panelRight = rect.Right - NotchInset * s;
        var artSize = 90f * s;
        var artRect = new RectangleF(panelLeft, cardY + 5f * s, artSize, artSize);
        var artCx = artRect.X + artRect.Width / 2f;
        var artCy = artRect.Y + artRect.Height / 2f;
        var textX = artRect.Right + 16f * s;
        var textW = panelRight - textX;

        if (_musicArt != null)
        {
            if (now < _artFlipUntilTick)
            {
                var elapsed = now - (_artFlipUntilTick - 4500);
                var remaining = _artFlipUntilTick - now;
                var flipScaleX = 1f;
                if (elapsed < 220) flipScaleX = (float)Math.Abs(Math.Cos((1.0 - elapsed / 220.0) * (Math.PI * 0.5)));
                else if (remaining < 220) flipScaleX = (float)Math.Abs(Math.Cos((1.0 - remaining / 220.0) * (Math.PI * 0.5)));
                flipScaleX = Math.Max(0.04f, flipScaleX);

                var st = g.Save();
                g.TranslateTransform(artCx, artCy);
                g.ScaleTransform(flipScaleX, 1f);
                g.TranslateTransform(-artCx, -artCy);
                DrawGlowingPillEyes(g, artCx, artCy, 2.6f * s);
                g.Restore(st);
            }
            else
            {
                using (var artPath = RoundedRect(artRect, NotchTileR * s))
                {
                    var st = g.Save();
                    g.SetClip(artPath);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(_musicArt, artRect);
                    g.Restore(st);
                }
                StrokeRounded(g, artRect, NotchTileR * s, VcHairline, 1f * s);
            }
            _hitZones.Add(new HitZone(artRect, () =>
            {
                _artFlipUntilTick = Environment.TickCount64 + 4500;
                _forceRender = true;
            }, 29));
        }
        else
        {
            var av = DrawAvatarTile(g, artRect.X, artRect.Y, s);
            _hitZones.Add(new HitZone(av, OnMascotBoop, 80));
        }

        var title = HasTrack ? _trackTitle : "Nothing Playing";
        var subtitle = HasTrack
            ? (string.IsNullOrWhiteSpace(_musicArtist) ? (_musicPlaying ? "Now Playing" : "Paused") : $"{_musicArtist} · {(_musicPlaying ? "Now Playing" : "Paused")}")
            : "Play something in Spotify, YouTube or Media Player";

        var titleW = _musicPlaying ? Math.Max(40f * s, textW - 28f * s) : textW;
        var subW = (HasTrack && _musicLyrics.Count > 0) ? Math.Max(40f * s, textW - 70f * s) : textW;

        using (var hb = new SolidBrush(VcInk))
        {
            g.DrawString(title, UiText(13.5f, s, bold: true), hb, new RectangleF(textX, cardY + 4f * s, titleW, 22f * s), SfLeftCenter);
        }
        using (var sb = new SolidBrush(VcMuted))
        {
            g.DrawString(subtitle, UiText(9f, s), sb, new RectangleF(textX, cardY + 27f * s, subW, 16f * s), SfLeftCenter);
        }

        var posSec = HasTrack && _musicDurSec > 0
            ? LyricsService.EstimatePosition(new NowPlayingInfo(_trackTitle, _musicArtist, _musicPlaying, null, null, "", _musicPosSec, _musicDurSec, _musicTimelineAt), DateTimeOffset.UtcNow)
            : 0;

        if (HasTrack && _musicLyrics.Count > 0)
        {
            var pinRect = new RectangleF(textX + textW - 48f * s, cardY + 26f * s, 48f * s, 18f * s);
            FillRounded(g, pinRect, NotchControlR * s, _lyricsStripPinned ? Color.FromArgb(255, 48, 48, 54) : VcRaised);
            StrokeRounded(g, pinRect, NotchControlR * s, _lyricsStripPinned ? VcAccent : VcHairline, 1f * s);
            DrawCaps(g, _lyricsStripPinned ? "Strip" : "Pin", pinRect.X, pinRect.Y, pinRect.Width, pinRect.Height, s, 8f, _lyricsStripPinned ? VcInk : VcMuted, 0.8f, center: true);
            _hitZones.Add(new HitZone(pinRect, () =>
            {
                _lyricsStripPinned = !_lyricsStripPinned;
                _forceRender = true;
            }, 28));
        }

        if (HasTrack && _musicDurSec > 1)
        {
            // Scrub bar sits to the right of the transport cluster, never on top of it.
            var barX = textX + 152f * s;
            var barW = Math.Max(40f * s, textW - 152f * s);
            var barY = cardY + 62f * s;
            var frac = (float)Math.Clamp(posSec / _musicDurSec, 0, 1);
            FillRounded(g, new RectangleF(barX, barY, barW, 3.2f * s), 1.6f * s, VcHairline);
            FillRounded(g, new RectangleF(barX, barY, Math.Max(3.2f * s, barW * frac), 3.2f * s), 1.6f * s, VcAccent);
            var tf = UiText(8.5f, s);
            using var tb = new SolidBrush(VcMuted);
            g.DrawString($"{(int)posSec / 60}:{(int)posSec % 60:D2}", tf, tb, new RectangleF(barX, barY + 7f * s, 44f * s, 14f * s), SfLeftCenter);
            g.DrawString($"{(int)_musicDurSec / 60}:{(int)_musicDurSec % 60:D2}", tf, tb, new RectangleF(barX + barW - 44f * s, barY + 7f * s, 44f * s, 14f * s), SfFarCenter);
            var seekBarRect = new RectangleF(barX, barY - 6f * s, barW, 16f * s);
            _hitZones.Add(new HitZone(seekBarRect, () =>
            {
                if (GetCursorPos(out var curPt) && ScreenToClient(_hwnd, ref curPt))
                {
                    var clickFrac = Math.Clamp((curPt.x - barX) / Math.Max(1f, barW), 0.0, 1.0);
                    var targetSec = clickFrac * _musicDurSec;
                    _musicPosSec = targetSec;
                    _musicTimelineAt = DateTimeOffset.UtcNow;
                    _ = NowPlayingService.TrySeekAsync(targetSec);
                    _forceRender = true;
                }
            }, 27));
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
                FillRounded(g, new RectangleF(bx, eqCy - bh / 2f, bw, bh), 1f * s, VcAccent);
            }
        }

        var ctrlY = cardY + 50f * s;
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

        // Spring-Scrolling Multi-Line Live Lyrics Viewport
        if (HasTrack && _musicLyrics.Count > 0 && _lyricsViewExpanded && _skSurface != null && rect.Height > 210f * s)
        {
            var vpTop = cardY + 102f * s;
            var vpBottom = rect.Bottom - 26f * s;
            if (vpBottom - vpTop > 40f * s)
            {
                var viewport = new SKRect(rect.X + 20f * s, vpTop, rect.Right - 20f * s, vpBottom);
                var activeIdx = LyricsService.ActiveLineIndex(_musicLyrics, posSec);
                SkiaLyricsRenderer.DrawMultiLineViewport(
                    _skSurface.Canvas,
                    _musicLyrics,
                    activeIdx,
                    posSec,
                    _lyricsScrollY,
                    viewport,
                    s,
                    _phase,
                    (seekSec, hitSkRect, zoneId) =>
                    {
                        var r = new RectangleF(hitSkRect.Left, hitSkRect.Top, hitSkRect.Width, hitSkRect.Height);
                        _hitZones.Add(new HitZone(r, () =>
                        {
                            _musicPosSec = seekSec;
                            _musicTimelineAt = DateTimeOffset.UtcNow;
                            _ = NowPlayingService.TrySeekAsync(seekSec);
                            _forceRender = true;
                        }, zoneId));
                    });
            }
        }
    }

    private static void DrawRoundControl(Graphics g, RectangleF bounds, int idx, bool primary, float s)
    {
        var hovered = _hoverIndex == idx || _pressedIndex == idx;
        var pressed = _pressedIndex == idx;
        var r = NotchControlR * s;
        if (primary)
        {
            var fill = pressed ? VcAccentPressed
                : (hovered ? VcAccentHover : VcAccent);
            FillRounded(g, bounds, r, fill);
        }
        else
        {
            FillRounded(g, bounds, r, hovered ? Color.FromArgb(255, 32, 32, 36) : VcRaised);
            StrokeRounded(g, bounds, r, hovered ? VcAccent : VcHairline, 1f * s);
        }
    }

    private static void DrawRecentPage(Graphics g, RectangleF rect, float s, float cardY)
    {
        var panelLeft = rect.X + NotchInset * s;
        var panelRight = rect.Right - NotchInset * s;
        var av = DrawAvatarTile(g, panelLeft, cardY + 6f * s, s);
        _hitZones.Add(new HitZone(new RectangleF(av.X - 4f * s, av.Y - 4f * s, av.Width + 8f * s, av.Height + 8f * s), OnMascotBoop, 80));

        var textX = av.Right + 14f * s;
        var textW = panelRight - textX;
        DrawSectionHeader(g, "Recent Commands", "Quickly reuse what you just said", textX, cardY + 3f * s, textW, s);
        DrawHairline(g, panelLeft, panelRight, cardY + 48f * s, s);

        if (_history.Count == 0)
        {
            using var eb = new SolidBrush(VcMuted);
            g.DrawString("No voice commands yet — press Ctrl+Space to start.", UiText(9.5f, s), eb,
                new RectangleF(textX, cardY + 58f * s, textW, 22f * s), SfLeftCenter);
            return;
        }

        var rowH = 23f * s;
        var rowGap = 3f * s;
        for (var h = 0; h < Math.Min(3, _history.Count); h++)
        {
            var row = new RectangleF(textX, cardY + 55f * s + h * (rowH + rowGap), textW, rowH);
            DrawFlatRow(g, row, VcAccent, s);
            using var rb = new SolidBrush(VcInk);
            g.DrawString(_history[h], UiText(9.5f, s), rb,
                new RectangleF(row.X + 24f * s, row.Y, row.Width - 34f * s, row.Height), SfLeftCenter);
        }
    }

    private static void DrawTasksPage(Graphics g, RectangleF rect, float s, float cardY)
    {
        var panelLeft = rect.X + NotchInset * s;
        var panelRight = rect.Right - NotchInset * s;
        var av = DrawAvatarTile(g, panelLeft, cardY + 6f * s, s);
        _hitZones.Add(new HitZone(new RectangleF(av.X - 4f * s, av.Y - 4f * s, av.Width + 8f * s, av.Height + 8f * s), OnMascotBoop, 80));

        var textX = av.Right + 14f * s;
        var textW = panelRight - textX;
        var data = NotchTaskStore.Load();
        var pending = data.Tasks.FindAll(t => !t.Done);
        var streak = data.StreakCount > 0 ? $" · {data.StreakCount}d streak" : "";
        var summary = pending.Count > 0 ? $"{pending.Count} active task{(pending.Count == 1 ? "" : "s")}{streak}" : $"All caught up{streak}";
        DrawSectionHeader(g, "Tasks & Reminders", summary, textX, cardY + 3f * s, textW, s);
        DrawHairline(g, panelLeft, panelRight, cardY + 48f * s, s);

        if (pending.Count == 0)
        {
            using var eb = new SolidBrush(VcMuted);
            g.DrawString("Say \"remind me to...\" or open Workspace to add tasks.", UiText(9.5f, s), eb,
                new RectangleF(textX, cardY + 58f * s, textW, 22f * s), SfLeftCenter);
            return;
        }

        var rowH = 23f * s;
        var rowGap = 3f * s;
        for (var i = 0; i < Math.Min(3, pending.Count); i++)
        {
            var row = new RectangleF(textX, cardY + 55f * s + i * (rowH + rowGap), textW, rowH);
            DrawFlatRow(g, row, VcAccent, s);
            using var rb = new SolidBrush(VcInk);
            g.DrawString(pending[i].Title, UiText(9.5f, s, bold: i == 0), rb,
                new RectangleF(row.X + 24f * s, row.Y, row.Width - 34f * s, row.Height), SfLeftCenter);
            if (i == 0)
            {
                // Active row marker: coral square + short coral underline.
                FillRounded(g, new RectangleF(row.X + 10f * s, row.Y + (row.Height - 10f * s) / 2f, 10f * s, 10f * s), 1f * s, VcAccent);
                FillRounded(g, new RectangleF(row.X, row.Bottom + 1f * s, 48f * s, 2f * s), 1f * s, VcAccent);
            }
        }
    }

    private static void DrawShelfAndControlsPage(Graphics g, RectangleF rect, float s, float cardY)
    {
        var panelLeft = rect.X + NotchInset * s;
        var panelRight = rect.Right - NotchInset * s;
        var av = DrawAvatarTile(g, panelLeft, cardY + 6f * s, s);
        _hitZones.Add(new HitZone(new RectangleF(av.X - 4f * s, av.Y - 4f * s, av.Width + 8f * s, av.Height + 8f * s), OnMascotBoop, 80));

        var textX = av.Right + 14f * s;
        var textW = panelRight - textX;
        var items = ShelfStore.Load();
        DrawSectionHeader(g, "Shelf & Quick Controls",
            items.Count == 0 ? "Drag & drop files onto the notch to pin them here." : "",
            textX, cardY + 3f * s, textW - 62f * s, s);
        if (items.Count > 0)
        {
            var clrRect = new RectangleF(panelRight - 56f * s, cardY + 3f * s, 56f * s, 22f * s);
            DrawGhostButton(g, clrRect, "Clear", 69, s);
            _hitZones.Add(new HitZone(clrRect, () => { ShelfStore.Clear(); _forceRender = true; }, 69));
        }
        DrawHairline(g, panelLeft, panelRight, cardY + 48f * s, s);

        if (items.Count > 0)
        {
            var chipW = (textW - 8f * s) / 2f;
            for (var i = 0; i < Math.Min(2, items.Count); i++)
            {
                var item = items[i];
                var chipRect = new RectangleF(textX + i * (chipW + 8f * s), cardY + 55f * s, chipW, 28f * s);
                var idx = 60 + i;
                var hov = _hoverIndex == idx || _pressedIndex == idx;
                FillRounded(g, chipRect, NotchControlR * s, hov ? Color.FromArgb(255, 32, 32, 36) : VcRaised);
                StrokeRounded(g, chipRect, NotchControlR * s, hov ? VcAccent : VcHairline, 1f * s);
                // Monochrome document/folder glyph — no colour emoji in the island.
                using (var pen = new Pen(VcMuted, 1f * s))
                {
                    var gx = chipRect.X + 10f * s;
                    var gy = chipRect.Y + (chipRect.Height - 10f * s) / 2f;
                    if (item.Kind == "folder")
                    {
                        g.DrawRectangle(pen, gx, gy + 1.5f * s, 10f * s, 7f * s);
                        g.DrawLine(pen, gx, gy + 1.5f * s, gx + 4f * s, gy + 1.5f * s);
                    }
                    else
                    {
                        g.DrawRectangle(pen, gx + 1f * s, gy, 8f * s, 10f * s);
                        g.DrawLine(pen, gx + 3f * s, gy + 3.5f * s, gx + 7f * s, gy + 3.5f * s);
                        g.DrawLine(pen, gx + 3f * s, gy + 6f * s, gx + 7f * s, gy + 6f * s);
                    }
                }
                using var tb = new SolidBrush(VcInk);
                g.DrawString(item.Name, UiText(9.5f, s), tb,
                    new RectangleF(chipRect.X + 27f * s, chipRect.Y, chipRect.Width - 35f * s, chipRect.Height), SfLeftCenter);
                var captured = item;
                _hitZones.Add(new HitZone(chipRect, () => { ShelfStore.OpenItem(captured); }, idx));
            }
        }

        // Bottom Quick Controls row: Mute | Vol - | Vol + | Snip | Lock
        string[] labels = { "Mute", "Vol −", "Vol +", "Snip", "Lock" };
        var btnGap = 6f * s;
        var btnW = (textW - btnGap * (labels.Length - 1)) / labels.Length;
        var btnY = cardY + (items.Count > 0 ? 90f : 58f) * s;
        var btnH = 30f * s;
        for (var c = 0; c < labels.Length; c++)
        {
            var bRect = new RectangleF(textX + c * (btnW + btnGap), btnY, btnW, btnH);
            var idx = 70 + c;
            DrawGhostButton(g, bRect, labels[c], idx, s);
            var cap = c;
            _hitZones.Add(new HitZone(bRect, () =>
            {
                if (cap == 0) SendMediaKey(0xAD); // VK_VOLUME_MUTE
                else if (cap == 1) SendMediaKey(0xAE); // VK_VOLUME_DOWN
                else if (cap == 2) SendMediaKey(0xAF); // VK_VOLUME_UP
                else if (cap == 3)
                {
                    _openedByHover = false;
                    ToggleOpen();
                    if (_onAskArea != null) _onAskArea();
                    else { try { _ = new AreaSnipOverlay((_, _) => { }); } catch { } }
                }
                else if (cap == 4)
                {
                    try { LockWorkStation(); } catch { }
                }
            }, idx));
        }
    }

    private static void SendMediaKey(byte vk)
    {
        try
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, 2, UIntPtr.Zero);
        }
        catch { }
    }

    private static void DrawAgentJobsPage(Graphics g, RectangleF rect, float s, float cardY)
    {
        var panelLeft = rect.X + NotchInset * s;
        var panelRight = rect.Right - NotchInset * s;
        var av = DrawAvatarTile(g, panelLeft, cardY + 6f * s, s);
        _hitZones.Add(new HitZone(new RectangleF(av.X - 4f * s, av.Y - 4f * s, av.Width + 8f * s, av.Height + 8f * s), OnMascotBoop, 80));

        var textX = av.Right + 14f * s;
        var textW = panelRight - textX;
        var items = CliNoticeStore.Load();
        var goal = GoalStoreView.Active();
        DrawSectionHeader(g, "CLI & Agent Jobs",
            goal != null ? "Active harness goal" : "Claude Code, Gemini CLI & background agents",
            textX, cardY + 3f * s, textW - 62f * s, s);
        if (items.Count > 0)
        {
            var clrRect = new RectangleF(panelRight - 56f * s, cardY + 3f * s, 56f * s, 22f * s);
            DrawGhostButton(g, clrRect, "Clear", 99, s);
            _hitZones.Add(new HitZone(clrRect, () => { CliNoticeStore.Clear(); _forceRender = true; }, 99));
        }
        DrawHairline(g, panelLeft, panelRight, cardY + 48f * s, s);

        var rowH = 32f * s;
        var rowGap = 5f * s;
        var rowTop = cardY + 55f * s;
        if (goal != null)
        {
            var goalRow = new RectangleF(textX, rowTop, textW, rowH);
            DrawFlatRow(g, goalRow, VcAccent, s);
            var titleX = goalRow.X + 24f * s;
            var titleW = goalRow.Width - 32f * s;
            using (var pb = new SolidBrush(VcInk))
            {
                g.DrawString(goal.Objective, UiText(9.8f, s, bold: true), pb,
                    new RectangleF(titleX, goalRow.Y + 3f * s, titleW, 15f * s), SfLeftCenter);
            }
            var checkpoint = string.IsNullOrWhiteSpace(goal.LastCheckpoint)
                ? $"GOAL · {goal.StepsTaken}/{goal.MaxSteps} steps"
                : $"GOAL · {goal.StepsTaken}/{goal.MaxSteps} · {goal.LastCheckpoint}";
            using (var db = new SolidBrush(VcMuted))
            {
                g.DrawString(checkpoint, UiText(8.5f, s), db,
                    new RectangleF(titleX, goalRow.Y + 17f * s, titleW, 13f * s), SfLeftCenter);
            }
            rowTop += rowH + rowGap;
        }

        if (items.Count == 0)
        {
            if (goal == null)
            {
                using var eb = new SolidBrush(VcMuted);
                g.DrawString("No active or recent agent notices.", UiText(9.5f, s), eb,
                    new RectangleF(textX, rowTop, textW, 22f * s), SfLeftCenter);
            }
            return;
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var maxRows = goal != null ? 1 : 2;
        for (var i = 0; i < Math.Min(maxRows, items.Count); i++)
        {
            var item = items[i];
            var row = new RectangleF(textX, rowTop + i * (rowH + rowGap), textW, rowH);
            var dotColor = item.Status switch
            {
                "approval" => VcWarn,
                "done" => VcSuccess,
                "error" => VcError,
                _ => VcInk,
            };
            DrawFlatRow(g, row, dotColor, s);

            var hasFile = !string.IsNullOrWhiteSpace(item.FilePath) && (File.Exists(item.FilePath) || Directory.Exists(item.FilePath));
            var btnW = (hasFile ? 48f : 60f) * s;
            var btnH = 22f * s;
            var btnRect = new RectangleF(row.Right - btnW - 8f * s, row.Y + (row.Height - btnH) / 2f, btnW, btnH);
            var idx = 90 + i;
            DrawGhostButton(g, btnRect, hasFile ? "Open" : "Dismiss", idx, s);
            var captured = item;
            _hitZones.Add(new HitZone(btnRect, () =>
            {
                if (hasFile) CliNoticeStore.OpenItem(captured);
                else { CliNoticeStore.Dismiss(captured.Id); _forceRender = true; }
            }, idx));

            var relTime = FormatRelativeTime(DateTimeOffset.FromUnixTimeMilliseconds(item.UpdatedUtcMs), nowUtc);
            var timeW = 44f * s;
            var timeRect = new RectangleF(btnRect.X - timeW - 4f * s, row.Y, timeW, row.Height);
            using (var tb = new SolidBrush(VcMuted))
            {
                g.DrawString(relTime, UiText(8.5f, s), tb, timeRect, SfFarCenter);
            }

            var titleX = row.X + 24f * s;
            var titleW = Math.Max(20f, timeRect.X - titleX - 4f * s);
            var primary = string.IsNullOrWhiteSpace(item.Title) ? item.Source : item.Title;
            var secondary = string.IsNullOrWhiteSpace(item.Detail) ? $"{item.Source} · {item.Status}" : $"{item.Source} · {item.Detail}";
            using (var pb = new SolidBrush(VcInk))
            {
                g.DrawString(primary, UiText(9.8f, s, bold: true), pb, new RectangleF(titleX, row.Y + 3f * s, titleW, 15f * s), SfLeftCenter);
            }
            using (var db = new SolidBrush(VcMuted))
            {
                g.DrawString(secondary, UiText(8.5f, s), db, new RectangleF(titleX, row.Y + 17f * s, titleW, 13f * s), SfLeftCenter);
            }
        }
    }

    private static readonly string[] NotchTabLabels = { "Home", "Chat", "Jobs", "Settings" };

    /// <summary>
    /// Segmented 4-tab bar (Home / Chat / Jobs / Settings). The sliding thumb
    /// follows <see cref="TabThumbSpring"/> so switching pages carries momentum
    /// instead of snapping.
    /// </summary>
    private static void DrawPageDots(Graphics g, RectangleF rect, float s)
    {
        const int tabCount = 4;
        var barH = 22f * s;
        var barW = Math.Min(rect.Width - 24f * s, 232f * s);
        var barX = rect.X + (rect.Width - barW) / 2f;
        var barY = rect.Bottom - barH - 6f * s;
        var barRect = new RectangleF(barX, barY, barW, barH);

        FillRounded(g, barRect, barH / 2f, VcRaised);
        StrokeRounded(g, barRect, barH / 2f, VcHairline, 1f * s);

        var tabW = barW / tabCount;
        var thumbX = barX + (float)TabThumbSpring.Position * tabW + 2f * s;
        var thumbW = tabW - 4f * s;
        FillRounded(
            g,
            new RectangleF(thumbX, barY + 2f * s, thumbW, barH - 4f * s),
            (barH - 4f * s) / 2f,
            VcAccent);

        for (var p = 0; p < tabCount; p++)
        {
            var idx = 40 + p;
            var hovered = _hoverIndex == idx || _pressedIndex == idx;
            var active = Math.Abs(TabThumbSpring.Position - p) < 0.5;
            var tabRect = new RectangleF(barX + p * tabW, barY, tabW, barH);
            var color = active ? Color.White : (hovered ? VcInk : VcMuted);
            using var tb = new SolidBrush(color);
            g.DrawString(NotchTabLabels[p], UiText(8.6f, s, bold: active), tb, tabRect, SfCenterCenter);

            var page = p;
            _hitZones.Add(new HitZone(tabRect, () => SetPage(page), idx));
        }
    }

    private static void DrawCompactOrVoiceContent(Graphics g, RectangleF rect, float s)
    {
        var now = Environment.TickCount64;
        var accent = CurrentAccent();
        var hasPopup = !_voiceActive && !_open && _popupUntilTick > now;
        var idle = !_voiceActive && !_open && !hasPopup && string.IsNullOrEmpty(_label) && !HasMusic;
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
            var voiceFont = UiText(11f, s);
            var displayLabel = _hudState == HudState.Listening ? TrimLeftToFit(g, _label, voiceFont, availW) : _label;
            using (var tb = new SolidBrush(VcInk))
            {
                g.DrawString(displayLabel, voiceFont, tb, new RectangleF(textX, rect.Y, availW, headerH), SfLeftCenter);
            }

            DrawVoiceStatusBadge(g, rect, headerH, s, accent);

            if (!string.IsNullOrEmpty(_body) && rect.Height > 64f * s)
            {
                var bodyTop = rect.Y + headerH + 2f * s;
                DrawHairline(g, rect.X + NotchInset * s, rect.Right - NotchInset * s, rect.Y + headerH, s);
                var bodyRect = new RectangleF(rect.X + NotchInset * s, bodyTop, rect.Width - 40f * s, rect.Bottom - bodyTop - 12f * s);
                if (bodyRect.Width > 8f && bodyRect.Height > 8f)
                {
                    var bodyFont = UiFont(10f, FontStyle.Regular, s);
                    using var bodyBrush = new SolidBrush(Ink(224));
                    g.DrawString(_body, bodyFont, bodyBrush, bodyRect, SfLeftTopWrap);
                }
            }
            return;
        }

        if (hasPopup)
        {
            DrawGlowingPillEyes(g, avatarCx, avatarCy, 1.0f * s);
            var popX = rect.X + 52f * s;
            var pf = UiText(9.8f, s, bold: true);
            if (_popupLevel01.HasValue)
            {
                var barW = 72f * s;
                var barH = 5f * s;
                var barX = rect.Right - 16f * s - barW;
                var barY = rect.Y + (rect.Height - barH) / 2f;
                var popW = Math.Max(24f, barX - popX - 8f * s);
                using (var pb = new SolidBrush(VcInk))
                {
                    g.DrawString(_popupTitle, pf, pb, new RectangleF(popX, rect.Y, popW, rect.Height), SfLeftCenter);
                }
                FillRounded(g, new RectangleF(barX, barY, barW, barH), 1f * s, VcHairline);
                var muted = string.Equals(_popupKind, "mute", StringComparison.OrdinalIgnoreCase) || _popupLevel01.Value <= 0.005;
                var fillW = Math.Max(barH, barW * (float)_popupLevel01.Value);
                var fillColor = muted ? Color.FromArgb(235, VcError.R, VcError.G, VcError.B) : VcAccent;
                if (!muted || _popupLevel01.Value > 0.005)
                {
                    FillRounded(g, new RectangleF(barX, barY, fillW, barH), barH / 2f, fillColor);
                }
            }
            else if (_popupKind.Contains("caps", StringComparison.OrdinalIgnoreCase))
            {
                var badgeW = 42f * s;
                var badgeH = 20f * s;
                var badgeX = rect.Right - 14f * s - badgeW;
                var badgeY = rect.Y + (rect.Height - badgeH) / 2f;
                var popW = Math.Max(24f, badgeX - popX - 8f * s);
                using (var pb = new SolidBrush(VcInk))
                {
                    g.DrawString(_popupTitle, pf, pb, new RectangleF(popX, rect.Y, popW, rect.Height), SfLeftCenter);
                }
                var isOn = _popupTitle.Contains("on", StringComparison.OrdinalIgnoreCase);
                var badgeRect = new RectangleF(badgeX, badgeY, badgeW, badgeH);
                FillRounded(g, badgeRect, NotchControlR * s, isOn ? VcAccent : VcRaised);
                StrokeRounded(g, badgeRect, NotchControlR * s, isOn ? VcAccent : VcHairline, 1f * s);
                DrawCaps(g, isOn ? "CAPS" : "OFF", badgeRect.X, badgeRect.Y, badgeRect.Width, badgeRect.Height, s, 7.8f,
                    isOn ? VcSurface : VcMuted, 0.8f, center: true);
            }
            else
            {
                var popW = Math.Max(24f, rect.Right - popX - 16f * s);
                using var pb = new SolidBrush(VcInk);
                g.DrawString(_popupTitle, pf, pb, new RectangleF(popX, rect.Y, popW, rect.Height), SfLeftCenter);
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
        var badgeReserve = _blackout ? 54f * s : 0f;
        var labelW = Math.Max(24f, rect.Right - labelX - 14f * s - badgeReserve);
        var font = isTimer ? UiText(12f, s, bold: true) : UiText(10.5f, s);
        using (var brush = new SolidBrush(VcInk))
        {
            var labelRect = new RectangleF(labelX, rect.Y, labelW, rect.Height - (isTimer ? 4f * s : 0f));
            g.DrawString(_label, font, brush, labelRect, SfLeftCenter);
        }
        if (_blackout)
        {
            var badgeW = 46f * s;
            var badgeH = 16f * s;
            var badgeRect = new RectangleF(rect.Right - badgeW - 10f * s, rect.Y + (rect.Height - badgeH) / 2f, badgeW, badgeH);
            using (var bg = new SolidBrush(Color.FromArgb(220, 34, 197, 94)))
            using (var bp = RoundedRect(badgeRect, 4f * s))
            using (var fg = new SolidBrush(Color.Black))
            using (var bf = UiFont(7.2f, FontStyle.Bold, s, mono: true))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.FillPath(bg, bp);
                g.DrawString("PRIVATE", bf, fg, badgeRect, sf);
            }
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
            var artRadius = NotchTileR * s;
            using (var ap = RoundedRect(artRect, artRadius))
            {
                var st = g.Save();
                g.SetClip(ap);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(_musicArt!, artRect);
                g.Restore(st);
            }
            StrokeRounded(g, artRect, artRadius, VcHairline, 1f * s);
        }
        else
        {
            DrawGlowingPillEyes(g, avatarCx, avatarCy, 1.0f * s);
        }

        var textX = hasArt ? artRect.Right + 10f * s : rect.X + 54f * s;
        var eqReserve = 58f * s;
        var textW = Math.Max(20f, rect.Right - textX - eqReserve);

        LyricLine? activeLine = null;
        double posSec = 0;
        if (_musicLyrics.Count > 0 && _musicDurSec > 0)
        {
            posSec = LyricsService.EstimatePosition(
                new NowPlayingInfo(_trackTitle, _musicArtist, _musicPlaying, null, null, "", _musicPosSec, _musicDurSec, _musicTimelineAt),
                DateTimeOffset.UtcNow);
            var idx = LyricsService.ActiveLineIndex(_musicLyrics, posSec);
            if (idx >= 0 && !string.IsNullOrWhiteSpace(_musicLyrics[idx].Text))
            {
                activeLine = _musicLyrics[idx];
            }
        }

        if (peek)
        {
            var tf = UiText(10f, s, bold: true);
            using (var tb = new SolidBrush(VcInk))
            {
                g.DrawString(_trackTitle, tf, tb, new RectangleF(textX, rect.Y + 7f * s, textW, 18f * s), SfLeftCenter);
            }
            if (activeLine != null && _skSurface != null)
            {
                SkiaLyricsRenderer.DrawKaraokeLine(
                    _skSurface.Canvas,
                    activeLine,
                    posSec,
                    new SKRect(textX, rect.Y + 24f * s, textX + textW, rect.Y + 42f * s),
                    11.2f * s,
                    isActive: true,
                    baseAlpha: 0.96f,
                    centerAlign: false,
                    enableGlow: false,
                    s,
                    _phase);
            }
            else
            {
                var af = UiText(8.5f, s);
                var subText = string.IsNullOrWhiteSpace(_musicArtist) ? "NOW PLAYING" : _musicArtist.ToUpperInvariant();
                using var ab = new SolidBrush(VcMuted);
                g.DrawString(subText, af, ab, new RectangleF(textX, rect.Y + 25f * s, textW, 16f * s), SfLeftCenter);
            }
        }
        else if (activeLine != null && _skSurface != null)
        {
            SkiaLyricsRenderer.DrawKaraokeLine(
                _skSurface.Canvas,
                activeLine,
                posSec,
                new SKRect(textX, rect.Y + 4f * s, textX + textW, rect.Bottom - 4f * s),
                12.2f * s,
                isActive: true,
                baseAlpha: 0.98f,
                centerAlign: false,
                enableGlow: true,
                s,
                _phase);
        }
        else
        {
            var tf = UiText(10f, s, bold: true);
            using (var tb = new SolidBrush(VcInk))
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
            FillRounded(g, new RectangleF(bx, eqCy - bh / 2f, bw, bh), 1f * s, VcAccent);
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
                FillRounded(g, new RectangleF(bx, cy - bh / 2f, barW, bh), 1f * s, Color.FromArgb(alpha, accent.R, accent.G, accent.B));
            }
            return;
        }
        if (_hudState is HudState.Thinking or HudState.Acting)
        {
            for (var i = 0; i < 3; i++)
            {
                var wave = (float)Math.Sin(_phase * 1.7 + i * 0.85);
                var alpha = (int)Math.Clamp(150 + 95 * wave, 70, 250);
                var sz = 4.6f * s;
                var cx = right - 5f * s - (2 - i) * 7.5f * s;
                var dy = wave * 2.4f * s;
                FillRounded(g, new RectangleF(cx - sz / 2f, cy - sz / 2f + dy, sz, sz), 1f * s,
                    Color.FromArgb(alpha, accent.R, accent.G, accent.B));
            }
            return;
        }
        if (_hudState == HudState.Done)
        {
            var cx = right - 10f * s;
            var r = 9.5f * s;
            FillRounded(g, new RectangleF(cx - r, cy - r, r * 2, r * 2), NotchControlR * s, Color.FromArgb(42, accent.R, accent.G, accent.B));
            StrokeRounded(g, new RectangleF(cx - r, cy - r, r * 2, r * 2), NotchControlR * s, accent, 1.2f * s);
            using var pen = new Pen(accent, 1.5f * s)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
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
            var box = new RectangleF(cx - r, cy - r, r * 2, r * 2);
            FillRounded(g, box, NotchControlR * s, Color.FromArgb((int)(42 * pulse), accent.R, accent.G, accent.B));
            using var pen = new Pen(Color.FromArgb((int)(240 * pulse), accent.R, accent.G, accent.B), 1.5f * s)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
            };
            StrokeRounded(g, box, NotchControlR * s, pen.Color, 1.2f * s);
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
            var closeRect = new RectangleF(right - 24f * s, cy - 11f * s, 22f * s, 22f * s);
            var hov = _hoverIndex == 91 || _pressedIndex == 91;
            FillRounded(g, closeRect, NotchControlR * s, hov ? Color.FromArgb(255, 32, 32, 36) : VcRaised);
            StrokeRounded(g, closeRect, NotchControlR * s, hov ? VcAccent : VcHairline, 1f * s);
            using var xp = new Pen(VcInk, 1.4f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            var m = 4.2f * s;
            var cx = closeRect.X + closeRect.Width / 2f;
            g.DrawLine(xp, cx - m, cy - m, cx + m, cy + m);
            g.DrawLine(xp, cx + m, cy - m, cx - m, cy + m);
            _hitZones.Add(new HitZone(closeRect, EndVoiceToResting, 91));
            return;
        }
        for (var i = 0; i < 3; i++)
        {
            var sz = 4.2f * s;
            var cx = right - 4f * s - (2 - i) * 6.5f * s;
            FillRounded(g, new RectangleF(cx - sz / 2f, cy - sz / 2f, sz, sz), 1f * s, VcInk);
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

    private static SKBitmap? DecodeSkArtwork(byte[] bytes)
    {
        try
        {
            return SKBitmap.Decode(bytes);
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
                HudState.Done => VcSuccess,
                HudState.Error => VcError,
                HudState.NeedsPermission => VcWarn,
                _ => VcAccent,
            };
        }
        if (_heartUntilTick > Environment.TickCount64)
            return IsNixi ? Color.FromArgb(255, 255, 45, 85) : Color.FromArgb(255, 255, 92, 138);
        return VcAccent;
    }

    private static void DrawGlowingPillEyes(Graphics g, float cx, float cy, float s)
    {
        var now = Environment.TickCount64;
        var drive = (float)_smoothedLevel;
        var accent = CurrentAccent();
        var heart = _heartUntilTick > now;
        var dizzy = _dizzyUntilTick > now;
        var isError = _voiceActive && _hudState == HudState.Error;
        var isDone = _voiceActive && _hudState == HudState.Done;
        var isWorking = _voiceActive && _hudState is HudState.Thinking or HudState.Acting;
        var isListening = _voiceActive && _hudState == HudState.Listening;
        var activeLook = isDone || isError || isWorking || isListening || heart || dizzy;
        var avatarR = 13.5f * s;

        if (IsNixi)
        {
            DrawNixiFace(g, cx, cy, s, accent, drive, activeLook, heart, isDone, isError, isListening);
            return;
        }

        // Soft radial bloom behind the visor (caller clips to capsule):
        // quiet at rest, brighter only while actively listening/working.
        DrawRadialGlow(g, cx, cy, avatarR * 1.85f, accent, activeLook ? 48 : 10);

        // Expanding sonic ripple on state change / hover pop
        if (_osAnimationsEnabled && _rippleProgress < 1.0)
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
        var bobY = !_osAnimationsEnabled ? 0f : (isListening
            ? -drive * 1.6f * s
            : (HasMusic ? (float)(Math.Sin(_phase * 1.8) * 0.9f * s) : 0f));
        var fy = cy + bobY;

        var mascot = GetMascotBitmap();
        if (mascot != null)
        {
            var breathe = !_osAnimationsEnabled ? 1f : (1f + (isListening ? (float)(drive * 0.025) : 0f) + (float)(Math.Sin(_phase * 0.9) * 0.006));
            var imgSize = avatarR * 2.34f * breathe;
            var imgRect = new RectangleF(cx - imgSize / 2f, fy - imgSize / 2f + 0.4f * s, imgSize, imgSize);

            var clipState = g.Save();
            using (var clipPath = new GraphicsPath())
            {
                clipPath.AddEllipse(cx - avatarR, fy - avatarR, avatarR * 2f, avatarR * 2f);
                g.SetClip(clipPath);

                var headState = g.Save();
                g.TranslateTransform(cx, fy);
                var wobble = dizzy && _osAnimationsEnabled ? (float)(Math.Sin(_phase * 3.5) * 8.0) : 0f;
                g.RotateTransform((float)(_gazeX * 5.0) + wobble + (HasMusic && _osAnimationsEnabled ? (float)(Math.Sin(_phase * 1.4) * 1.8) : 0f));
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

                if (dizzy)
                {
                    using var lidBrush = new SolidBrush(Color.FromArgb(242, 255, 232, 222));
                    using var dizzyPen = new Pen(Color.FromArgb(255, 32, 28, 60), 1.35f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    for (var side = 0; side < 2; side++)
                    {
                        var ex = side == 0 ? leftEx : rightEx;
                        g.FillEllipse(lidBrush, ex - eyeR * 1.1f, imgEyeY - eyeR * 0.8f, eyeR * 2.2f, eyeR * 1.6f);
                        g.DrawLine(dizzyPen, ex - eyeR * 0.7f, imgEyeY - eyeR * 0.55f, ex + eyeR * 0.7f, imgEyeY + eyeR * 0.55f);
                        g.DrawLine(dizzyPen, ex + eyeR * 0.7f, imgEyeY - eyeR * 0.55f, ex - eyeR * 0.7f, imgEyeY + eyeR * 0.55f);
                    }
                }
                else if (heart)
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
            : isStatusRing ? Color.FromArgb(210, accent.R, accent.G, accent.B) : VcHairline;
        using var ringPen = new Pen(ringColor, 1.15f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (isWorking && _osAnimationsEnabled)
        {
            var startDeg = (float)((_phase * 42.0) % 360.0);
            g.DrawArc(ringPen, cx - avatarR, fy - avatarR, avatarR * 2f, avatarR * 2f, startDeg, 230f);
        }
        else
        {
            g.DrawEllipse(ringPen, cx - avatarR, fy - avatarR, avatarR * 2f, avatarR * 2f);
        }
    }

    /// <summary>
    /// Heynixi's two-eye face: pure white vertical ovals on the black pill,
    /// with a restrained blue halo only while active. No mascot, no outline.
    /// </summary>
    private static void DrawNixiFace(Graphics g, float cx, float cy, float s, Color accent,
        float drive, bool activeLook, bool heart, bool isDone, bool isError, bool isListening)
    {
        if (activeLook || _rippleProgress < 1.0)
        {
            DrawRadialGlow(g, cx, cy, 22f * s, accent, activeLook ? 40 : 0);
            if (_osAnimationsEnabled && _rippleProgress < 1.0)
            {
                var rr = (12f + (float)_rippleProgress * 14f) * s;
                var ra = (int)((1.0 - _rippleProgress) * 120);
                if (ra > 4)
                {
                    using var rp = new Pen(Color.FromArgb(ra, accent.R, accent.G, accent.B), 1.2f * s);
                    g.DrawEllipse(rp, cx - rr, cy - rr * 0.8f, rr * 2f, rr * 1.6f);
                }
            }
        }

        var blink = _blinkVal > 0.45;
        var eyeGap = 5.6f * s;
        var eyeW = 5.2f * s;
        var eyeH = (isListening ? 10.5f + drive * 3.2f : 11.5f) * s;
        if (blink) eyeH = 1.4f * s;
        if (isDone) eyeH *= 0.72f;
        var gx = (float)(_gazeX * 1.1 * s);
        var gy = (float)(_gazeY * 0.9 * s);
        var eyeColor = heart ? Color.FromArgb(255, 255, 70, 120)
            : isError ? Color.FromArgb(255, 255, 110, 100)
            : Color.FromArgb(255, 250, 250, 252);

        for (var side = -1; side <= 1; side += 2)
        {
            var ex = cx + side * eyeGap + gx;
            var ey = cy + gy;
            if (isDone)
            {
                using var happyPen = new Pen(eyeColor, 2.0f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(happyPen, ex - eyeW * 0.75f, ey - eyeH * 0.55f, eyeW * 1.5f, eyeH * 1.1f, 200, 140);
            }
            else
            {
                FillRounded(g, new RectangleF(ex - eyeW / 2f, ey - eyeH / 2f, eyeW, eyeH),
                    Math.Min(eyeW / 2f, 3f * s), eyeColor);
            }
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
            if (_dizzyUntilTick > Environment.TickCount64)
            {
                using var dizzyPen = new Pen(Color.FromArgb(255, 32, 28, 60), 1.5f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(dizzyPen, ex - 1.8f * s, eyeY - 1.6f * s, ex + 1.8f * s, eyeY + 1.6f * s);
                g.DrawLine(dizzyPen, ex + 1.8f * s, eyeY - 1.6f * s, ex - 1.8f * s, eyeY + 1.6f * s);
            }
            else if (heart)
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
        using var pen = new Pen(Color.FromArgb(alpha, VcInk.R, VcInk.G, VcInk.B), 1.35f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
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
        var color = kind == 1
            ? Color.FromArgb(255, 12, 14, 18)
            : Color.FromArgb(alpha, VcInk.R, VcInk.G, VcInk.B);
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

    private static Font UiFont(float pt, FontStyle style, float s, bool mono = false, bool display = false)
    {
        var scaleKey = Math.Max(50, (int)Math.Round(s * 100));
        var key = (pt, style, mono, display, scaleKey);
        if (FontCache.TryGetValue(key, out var cached)) return cached;
        // Cascadia Mono carries the terminal-grade notch language; Segoe UI
        // stays for long-form voice answers and lyrics.
        var family = mono ? "Cascadia Mono" : "Segoe UI";
        var font = new Font(family, Math.Max(6f, pt * s), style, GraphicsUnit.Point);
        FontCache[key] = font;
        return font;
    }

    // ── Notch design system ───────────────────────────────────────────────
    // Two switchable, coherent looks:
    //  • Terminal — matte-black HUD sampled from the reference video:
    //    #0A0A0B / #141416 / #2A2A2E / #EDEDED / #707076 / #FD4157,
    //    5px square controls and tracked uppercase Cascadia Mono labels.
    //  • Nixi — Heynixi-inspired iOS/Apple look: pure-black pill with
    //    two white oval eyes, #3882F6 single blue accent, 14px hairline
    //    cards, no gradients on cards, clean Segoe UI typography.
    private const float NotchInset = 20f;
    private const float NotchAvatarSz = 40f;
    private static float NotchTileR => IsNixi ? 14f : 6f;
    private static float NotchControlR => IsNixi ? 10f : 5f;
    private static float NotchRowR => IsNixi ? 14f : 5f;

    private static Color VcSurface => IsNixi
        ? Color.FromArgb(255, 9, 9, 11)
        : Color.FromArgb(255, 10, 10, 11);
    private static Color VcRaised => IsNixi
        ? Color.FromArgb(255, 24, 24, 28)
        : Color.FromArgb(255, 20, 20, 22);
    private static Color VcHairline => IsNixi
        ? Color.FromArgb(255, 42, 42, 48)
        : Color.FromArgb(255, 42, 42, 46);
    private static Color VcInk => IsNixi
        ? Color.FromArgb(255, 250, 250, 250)
        : Color.FromArgb(255, 237, 237, 237);
    private static Color VcMuted => IsNixi
        ? Color.FromArgb(255, 161, 161, 170)
        : Color.FromArgb(255, 112, 112, 118);
    private static Color VcAccent => IsNixi
        ? Color.FromArgb(255, 59, 130, 246)   // Studio blue #3B82F6
        : Color.FromArgb(255, 253, 65, 87);
    private static Color VcAccentHover => IsNixi
        ? Color.FromArgb(255, 76, 144, 255)
        : Color.FromArgb(255, 255, 84, 105);
    private static Color VcAccentPressed => IsNixi
        ? Color.FromArgb(255, 42, 107, 224)
        : Color.FromArgb(255, 224, 52, 72);
    private static Color VcSuccess => IsNixi
        ? Color.FromArgb(255, 52, 199, 89)
        : Color.FromArgb(255, 253, 65, 87);
    private static Color VcError => IsNixi
        ? Color.FromArgb(255, 255, 59, 48)
        : Color.FromArgb(255, 255, 88, 76);
    private static Color VcWarn => IsNixi
        ? Color.FromArgb(255, 255, 159, 10)
        : Color.FromArgb(255, 255, 176, 46);

    private static Color Ink(int alpha) => IsNixi
        ? Color.FromArgb(alpha, 245, 245, 247)
        : Color.FromArgb(alpha, 237, 237, 237);
    private static Color Silver(int alpha) => IsNixi
        ? Color.FromArgb(alpha, 152, 152, 159)
        : Color.FromArgb(alpha, 140, 140, 148);
    private static Color Surface(int alpha) => Color.FromArgb(alpha, 255, 255, 255);
    private static Font UiText(float pt, float s, bool bold = false) =>
        UiFont(pt, bold ? FontStyle.Bold : FontStyle.Regular, s, mono: !IsNixi);

    private static void DrawHairline(Graphics g, float x1, float x2, float y, float s)
    {
        using var pen = new Pen(VcHairline, 1f * s);
        g.DrawLine(pen, x1, y, x2, y);
    }

    /// <summary>Micro-label: tracked uppercase in Terminal, clean iOS label in Nixi.</summary>
    private static void DrawCaps(Graphics g, string text, float x, float y, float w, float h, float s,
        float pt = 8.5f, Color? color = null, float tracking = 1.2f, bool center = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (IsNixi)
        {
            using var nBrush = new SolidBrush(color ?? VcMuted);
            using var nFmt = new StringFormat(StringFormatFlags.NoWrap)
            {
                Alignment = center ? StringAlignment.Center : StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.None,
            };
            g.DrawString(text, UiText(pt + 0.5f, s, bold: true), nBrush,
                new RectangleF(x, y, w, h), nFmt);
            return;
        }
        var font = UiText(pt, s);
        var chars = text.ToUpperInvariant().ToCharArray();
        using var brush = new SolidBrush(color ?? VcMuted);
        var single = new StringFormat(StringFormatFlags.NoWrap)
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.None,
        };
        // Measure the whole run once: GDI+ pads each MeasureString call, so
        // summing single-character widths inflates the run and makes tabs collide.
        var upper = text.ToUpperInvariant();
        var rawW = g.MeasureString(upper, font, int.MaxValue, single).Width;
        var advance = Math.Max(font.SizeInPoints * 0.65f * s, rawW / chars.Length) + tracking * s;
        var total = advance * chars.Length;
        var startX = center ? x + Math.Max(0f, (w - total) / 2f) : x;
        var top = y + (h - font.GetHeight(g)) / 2f;
        for (var i = 0; i < chars.Length; i++)
        {
            g.DrawString(chars[i].ToString(), font, brush, new RectangleF(startX, top, Math.Max(advance, 6f * s), h), single);
            startX += advance;
        }
        single.Dispose();
    }

    private static RectangleF DrawAvatarTile(Graphics g, float x, float y, float s)
    {
        var tile = new RectangleF(x, y, NotchAvatarSz * s, NotchAvatarSz * s);
        var active = _voiceActive || _hudState is HudState.Thinking or HudState.Acting or HudState.Listening;
        FillRounded(g, tile, NotchTileR * s, active ? VcAccent : VcRaised);
        if (!active) StrokeRounded(g, tile, NotchTileR * s, VcHairline, 1f * s);
        var cx = tile.X + tile.Width / 2f;
        var cy = tile.Y + tile.Height / 2f;
        if (IsNixi)
        {
            for (var side = -1; side <= 1; side += 2)
            {
                FillRounded(g, new RectangleF(cx + side * 4.5f * s - 2.1f * s, cy - 5f * s, 4.2f * s, 10f * s),
                    2.1f * s, active ? Surface(255) : VcInk);
            }
        }
        else
        {
            var r = 7f * s;
            using var pen = new Pen(active ? VcSurface : VcMuted, 1.5f * s);
            g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
        }
        return tile;
    }

    private static void DrawSectionHeader(Graphics g, string title, string subtitle, float x, float y, float w, float s)
    {
        DrawCaps(g, title, x, y, w, 15f * s, s, 8.5f, VcMuted, 1.4f);
        if (!string.IsNullOrEmpty(subtitle))
        {
            using var sb = new SolidBrush(Silver(148));
            g.DrawString(subtitle, UiText(9f, s), sb, new RectangleF(x, y + 17f * s, w, 16f * s), SfLeftCenter);
        }
    }

    private static void DrawGhostButton(Graphics g, RectangleF bounds, string text, int idx, float s, bool primary = false)
    {
        var hovered = _hoverIndex == idx || _pressedIndex == idx;
        var pressed = _pressedIndex == idx;
        var r = NotchControlR * s;
        if (primary)
        {
            var fill = pressed ? VcAccentPressed
                : (hovered ? VcAccentHover : VcAccent);
            FillRounded(g, bounds, r, fill);
        }
        else
        {
            FillRounded(g, bounds, r, hovered
                ? (IsNixi ? Color.FromArgb(255, 44, 44, 46) : Color.FromArgb(255, 32, 32, 36))
                : VcRaised);
            StrokeRounded(g, bounds, r, hovered
                ? (IsNixi ? Color.FromArgb(255, 72, 72, 74) : Color.FromArgb(255, 78, 78, 86))
                : VcHairline, 1f * s);
        }
        DrawCaps(g, text, bounds.X + 6f * s, bounds.Y, bounds.Width - 12f * s, bounds.Height, s,
            8.5f, primary ? VcSurface : Ink(hovered ? 255 : 224), 0.8f, center: true);
    }

    private static void DrawFlatRow(Graphics g, RectangleF bounds, Color? accent, float s, bool checkedBox = false)
    {
        FillRounded(g, bounds, NotchRowR * s, VcRaised);
        StrokeRounded(g, bounds, NotchRowR * s, VcHairline, 1f * s);
        var box = new RectangleF(bounds.X + 10f * s, bounds.Y + (bounds.Height - 10f * s) / 2f, 10f * s, 10f * s);
        if (checkedBox) FillRounded(g, box, 2f * s, accent ?? VcAccent);
        else StrokeRounded(g, box, 2f * s, VcMuted, 1f * s);
    }

    private static void DrawWorkingSweep(Graphics g, GraphicsPath pillPath, RectangleF rect, float s, Color accent)
    {
        if (!_voiceActive || !_osAnimationsEnabled) return;
        if (_hudState is not (HudState.Thinking or HudState.Listening)) return;
        if (rect.Width < 2f || rect.Height < 2f) return;

        var isThinking = _hudState == HudState.Thinking;
        // Travelling sweep center in [-0.25, 1.25] across the notch width.
        var period = isThinking ? 1.55 : 2.35;
        var sweepFrac = (float)(((_phase * (1.0 / period)) % 1.5) - 0.25);
        var sigma = isThinking ? 0.17f : 0.22f;
        var peakAlpha = isThinking
            ? 185
            : Math.Clamp(115 + (int)(_smoothedLevel * 70.0), 115, 185);

        var hotColor = Color.FromArgb(
            255,
            Math.Min(255, accent.R + (255 - accent.R) / 3),
            Math.Min(255, accent.G + (255 - accent.G) / 3),
            Math.Min(255, accent.B + (255 - accent.B) / 3));

        float[] positions = { 0f, 0.16f, 0.33f, 0.5f, 0.67f, 0.84f, 1f };
        var colors = new Color[positions.Length];
        for (var i = 0; i < positions.Length; i++)
        {
            var d = (positions[i] - sweepFrac) / sigma;
            var intensity = (float)Math.Exp(-(d * d));
            var a = Math.Clamp((int)(peakAlpha * intensity), 0, 255);
            colors[i] = Color.FromArgb(a, hotColor.R, hotColor.G, hotColor.B);
        }

        using var sweepBrush = new LinearGradientBrush(rect, Color.Transparent, Color.Transparent, 0f);
        sweepBrush.InterpolationColors = new ColorBlend { Positions = positions, Colors = colors };
        using var sweepPen = new Pen(sweepBrush, (isThinking ? 1.6f : 1.35f) * s)
        {
            LineJoin = LineJoin.Round,
        };
        g.DrawPath(sweepPen, pillPath);

        // Subtle inner rim shimmer clipped to the capsule so the active edge feels alive.
        var shimmerSave = g.Save();
        g.SetClip(pillPath, CombineMode.Intersect);
        var cx = rect.X + sweepFrac * rect.Width;
        var glowR = Math.Max(14f * s, rect.Height * 0.95f);
        DrawRadialGlow(g, cx, rect.Bottom - 1f * s, glowR, accent, isThinking ? 38 : 26);
        g.Restore(shimmerSave);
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

    /// <summary>Exact quadratic Bezier segment, expressed as a cubic for GDI+.</summary>
    private static void AddQuad(GraphicsPath path, PointF from, PointF control, PointF to)
    {
        var c1 = new PointF(from.X + (2f / 3f) * (control.X - from.X), from.Y + (2f / 3f) * (control.Y - from.Y));
        var c2 = new PointF(to.X + (2f / 3f) * (control.X - to.X), to.Y + (2f / 3f) * (control.Y - to.Y));
        path.AddBezier(from, c1, c2, to);
    }

    /// <summary>
    /// Two-radius Dynamic Notch bowtie (Boring.Notch / DynamicNotchKit geometry).
    /// Top corners pinch inward toward the screen edge; bottom corners carry the
    /// panel weight. Top and bottom radii animate independently with the shell.
    /// </summary>
    private static GraphicsPath TopFlushNotchPath(RectangleF bounds, float topRadius, float bottomRadius)
    {
        var path = new GraphicsPath();
        var tr = Math.Max(1f, Math.Min(topRadius, Math.Min(bounds.Width * 0.28f, bounds.Height * 0.75f)));
        var br = Math.Max(1f, Math.Min(bottomRadius, Math.Min(bounds.Width * 0.40f, bounds.Height * 0.85f)));
        var left = bounds.Left;
        var top = bounds.Top;
        var right = bounds.Right;
        var bottom = bounds.Bottom;

        path.AddLine(new PointF(left + tr, top), new PointF(right - tr, top));
        // Upper-right shoulder: concave pinch from screen edge into the shell.
        AddQuad(path,
            new PointF(right - tr, top),
            new PointF(right - tr * 0.12f, top + tr * 0.12f),
            new PointF(right, top + tr));
        path.AddLine(new PointF(right, top + tr), new PointF(right, bottom - br));
        AddQuad(path,
            new PointF(right, bottom - br),
            new PointF(right, bottom),
            new PointF(right - br, bottom));
        path.AddLine(new PointF(right - br, bottom), new PointF(left + br, bottom));
        AddQuad(path,
            new PointF(left + br, bottom),
            new PointF(left, bottom),
            new PointF(left, bottom - br));
        path.AddLine(new PointF(left, bottom - br), new PointF(left, top + tr));
        AddQuad(path,
            new PointF(left, top + tr),
            new PointF(left + tr * 0.12f, top + tr * 0.12f),
            new PointF(left + tr, top));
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

    private static bool AreOsAnimationsEnabled(long now)
    {
        if (now - _lastAnimCheckTick >= 5000)
        {
            _lastAnimCheckTick = now;
            try
            {
                if (SystemParametersInfo(0x1042, 0, out var enabled, 0))
                {
                    _osAnimationsEnabled = enabled;
                }
            }
            catch { }
        }
        return _osAnimationsEnabled;
    }

    private static string TrimLeftToFit(Graphics g, string text, Font font, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0) return text;
        if (g.MeasureString(text, font, int.MaxValue, SfLeftCenter).Width <= maxWidth) return text;

        var lo = 1;
        var hi = text.Length;
        var best = "...";
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            var candidate = "..." + text.Substring(text.Length - mid);
            if (g.MeasureString(candidate, font, int.MaxValue, SfLeftCenter).Width <= maxWidth)
            {
                best = candidate;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return best;
    }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, out bool pvParam, uint fWinIni);

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("shell32.dll")] private static extern void DragAcceptFiles(IntPtr hWnd, bool fAccept);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFile(IntPtr hDrop, uint iFile, System.Text.StringBuilder? lpszFile, uint cch);
    [DllImport("shell32.dll")] private static extern void DragFinish(IntPtr hDrop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(int exStyle, string cls, string title, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr hWnd, int nIDEvent, uint uElapse, IntPtr lpTimerFunc);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT pt, int dwFlags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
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
