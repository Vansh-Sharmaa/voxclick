#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using SkiaSharp;

namespace VoxClick.Windows;

/// <summary>
/// True per-pixel-alpha (UpdateLayeredWindow) + SkiaSharp click-through screen overlay.
/// Renders smooth Catmull-Rom strokes (pen, marker), rings, boxes, arrows, and labels
/// with spring pop-in animation, and automatically clears on user mouse click or scroll
/// via <see cref="StaleScreenWatch"/>.
/// </summary>
internal sealed class SkiaScreenOverlay : IDisposable
{
    public enum MarkCategory
    {
        Drawing,
        Target,
        Guide,
    }

    public enum MarkKind
    {
        Pen,
        Marker,
        Ring,
        Box,
        Arrow,
        Label,
    }

    private sealed class OverlayMark
    {
        public required MarkCategory Category { get; init; }
        public required MarkKind Kind { get; init; }
        public required SKColor Color { get; init; }
        public float Thickness { get; init; } = 2.5f;
        public long CreatedTimestamp { get; init; }

        // Stroke points (Pen / Marker)
        public SKPoint[]? Points { get; init; }

        // Geometry (Ring / Box / Arrow / Label)
        public float X { get; init; }
        public float Y { get; init; }
        public float X2 { get; init; }
        public float Y2 { get; init; }
        public float Width { get; init; }
        public float Height { get; init; }
        public float Radius { get; init; }
        public string? Text { get; init; }
    }

    /// <summary>
    /// Watches for real user mouse clicks or scroll wheel events via a low-level
    /// mouse hook (<c>WH_MOUSE_LL</c>) and notifies the overlay to clear stale marks.
    /// Programmatically injected input (<c>LLMHF_INJECTED</c>) is ignored.
    /// </summary>
    internal sealed class StaleScreenWatch : IDisposable
    {
        private const int WhMouseLl = 14;
        private const int WmLButtonDown = 0x0201;
        private const int WmRButtonDown = 0x0204;
        private const int WmMButtonDown = 0x0207;
        private const int WmMouseWheel = 0x020A;
        private const int WmMouseHWheel = 0x020E;
        private const uint LlmhfInjected = 0x00000001;
        private const uint LlmhfLowerIlInjected = 0x00000002;

        private readonly Action _onStale;
        private LowLevelMouseProc? _proc;
        private IntPtr _hook = IntPtr.Zero;
        private bool _disposed;

        public StaleScreenWatch(Action onStale)
        {
            _onStale = onStale ?? throw new ArgumentNullException(nameof(onStale));
        }

        public bool IsWatching => _hook != IntPtr.Zero;

        public void Start()
        {
            if (_disposed || _hook != IntPtr.Zero) return;
            _proc ??= HookCallback;
            _hook = SetWindowsHookEx(WhMouseLl, _proc, GetModuleHandle(null), 0);
        }

        public void Stop()
        {
            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == WmLButtonDown ||
                    msg == WmRButtonDown ||
                    msg == WmMButtonDown ||
                    msg == WmMouseWheel ||
                    msg == WmMouseHWheel)
                {
                    var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    if ((info.flags & (LlmhfInjected | LlmhfLowerIlInjected)) == 0)
                    {
                        _onStale();
                    }
                }
            }

            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            _proc = null;
        }

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    }

    private const int WmTimer = 0x0113;
    private const int WmEraseBkgnd = 0x0014;
    private const int WmUser = 0x0400;
    private const int WmRenderRequest = WmUser + 101;
    private const int WmStaleClear = WmUser + 102;

    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExTopmost = 0x00000008;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const int SwShowNoActivate = 4;
    private const int SwHide = 0;

    private const int TimerId = 1;
    private const uint TimerIntervalMs = 16;
    private const float SpringDurationSec = 0.28f;
    private const long StaleGraceMs = 120;

    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;
    private const int UlwAlpha = 0x02;

    private static readonly IntPtr HwndTopmost = new(-1);

    private readonly object _lock = new();
    private readonly List<OverlayMark> _marks = new();
    private readonly DispatcherQueue? _dispatcher;
    private readonly StaleScreenWatch _staleWatch;

    private IntPtr _hwnd;
    private WndProcDelegate? _wndProc;
    private bool _timerRunning;
    private bool _visible = true;
    private bool _paused;
    private bool _staleWatchEnabled = true;
    private bool _disposed;
    private long _lastMarkTickMs;

    private int _vLeft;
    private int _vTop;
    private int _vWidth;
    private int _vHeight;

    private IntPtr _memDc;
    private IntPtr _dibBmp;
    private IntPtr _dibOldBmp;
    private IntPtr _dibBits;
    private int _dibW;
    private int _dibH;
    private SKSurface? _skSurface;

    private static readonly SKTypeface LabelTypeface =
        SKTypeface.FromFamilyName(
            "Segoe UI",
            SKFontStyleWeight.SemiBold,
            SKFontStyleWidth.Normal,
            SKFontStyleSlant.Upright)
        ?? SKTypeface.Default;

    public SkiaScreenOverlay(DispatcherQueue? dispatcher = null)
    {
        _dispatcher = dispatcher ?? DispatcherQueue.GetForCurrentThread();
        _staleWatch = new StaleScreenWatch(() =>
        {
            if (!_staleWatchEnabled || _disposed) return;
            if (Environment.TickCount64 - _lastMarkTickMs < StaleGraceMs) return;

            if (_hwnd != IntPtr.Zero)
            {
                PostMessage(_hwnd, WmStaleClear, IntPtr.Zero, IntPtr.Zero);
            }
        });
    }

    public bool StaleWatchEnabled
    {
        get => _staleWatchEnabled;
        set
        {
            _staleWatchEnabled = value;
            if (!value) _staleWatch.Stop();
        }
    }

    public void AddPenStroke(IReadOnlyList<SKPoint> points, SKColor color, float thickness = 3f, MarkCategory category = MarkCategory.Drawing)
        => AddStroke(MarkKind.Pen, points, color, thickness, category);

    public void AddMarkerStroke(IReadOnlyList<SKPoint> points, SKColor color, float thickness = 18f, MarkCategory category = MarkCategory.Drawing)
        => AddStroke(MarkKind.Marker, points, color, thickness, category);

    public void AddRing(float x, float y, float radius, SKColor color, float thickness = 2.5f, MarkCategory category = MarkCategory.Drawing)
    {
        if (radius <= 0) return;
        AddMark(new OverlayMark
        {
            Category = category,
            Kind = MarkKind.Ring,
            X = x,
            Y = y,
            Radius = radius,
            Color = color,
            Thickness = thickness,
            CreatedTimestamp = Stopwatch.GetTimestamp(),
        });
    }

    public void AddBox(float x, float y, float width, float height, SKColor color, string? label = null, float thickness = 2f, MarkCategory category = MarkCategory.Target)
    {
        if (width <= 0 || height <= 0) return;
        AddMark(new OverlayMark
        {
            Category = category,
            Kind = MarkKind.Box,
            X = x,
            Y = y,
            Width = width,
            Height = height,
            Color = color,
            Text = label,
            Thickness = thickness,
            CreatedTimestamp = Stopwatch.GetTimestamp(),
        });
    }

    public void AddArrow(float x1, float y1, float x2, float y2, SKColor color, float thickness = 2.5f, MarkCategory category = MarkCategory.Drawing)
    {
        AddMark(new OverlayMark
        {
            Category = category,
            Kind = MarkKind.Arrow,
            X = x1,
            Y = y1,
            X2 = x2,
            Y2 = y2,
            Color = color,
            Thickness = thickness,
            CreatedTimestamp = Stopwatch.GetTimestamp(),
        });
    }

    public void AddLabel(float x, float y, string text, SKColor color, MarkCategory category = MarkCategory.Target)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        AddMark(new OverlayMark
        {
            Category = category,
            Kind = MarkKind.Label,
            X = x,
            Y = y,
            Text = text,
            Color = color,
            CreatedTimestamp = Stopwatch.GetTimestamp(),
        });
    }

    public void ClearCategory(MarkCategory category)
    {
        lock (_lock)
        {
            _marks.RemoveAll(m => m.Category == category);
        }
        RequestRender();
    }

    public void ClearAll()
    {
        lock (_lock)
        {
            _marks.Clear();
        }
        RequestRender();
    }

    public void SetVisible(bool visible)
    {
        _visible = visible;
        RequestRender();
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (paused)
        {
            ClearAll();
        }
        else
        {
            RequestRender();
        }
    }

    private void AddStroke(MarkKind kind, IReadOnlyList<SKPoint> points, SKColor color, float thickness, MarkCategory category)
    {
        if (points == null || points.Count == 0) return;
        var copy = new SKPoint[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            copy[i] = points[i];
        }

        AddMark(new OverlayMark
        {
            Category = category,
            Kind = kind,
            Points = copy,
            Color = color,
            Thickness = thickness,
            CreatedTimestamp = Stopwatch.GetTimestamp(),
        });
    }

    private void AddMark(OverlayMark mark)
    {
        if (_disposed || _paused) return;

        lock (_lock)
        {
            _marks.Add(mark);
            _lastMarkTickMs = Environment.TickCount64;
        }
        RequestRender();
    }

    private void RequestRender()
    {
        if (_disposed) return;

        if (_dispatcher != null && !_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(RenderAndManageLoop);
            return;
        }

        if (_hwnd != IntPtr.Zero)
        {
            PostMessage(_hwnd, WmRenderRequest, IntPtr.Zero, IntPtr.Zero);
        }
        else
        {
            RenderAndManageLoop();
        }
    }

    private void EnsureWindow()
    {
        if (_hwnd != IntPtr.Zero || _disposed) return;

        _wndProc = WndProc;
        var wc = new WNDCLASSEX
        {
            cbSize = Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = GetModuleHandle(null),
            lpszClassName = "VoxClickSkiaScreenOverlayClass",
        };
        RegisterClassEx(ref wc);

        _hwnd = CreateWindowEx(
            WsExLayered | WsExTransparent | WsExTopmost | WsExToolWindow | WsExNoActivate,
            "VoxClickSkiaScreenOverlayClass",
            string.Empty,
            WsPopup,
            0, 0, 100, 100,
            IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);

        if (_hwnd != IntPtr.Zero)
        {
            CaptureExclusion.Apply(_hwnd);
        }
    }

    private void UpdateVirtualScreenBounds()
    {
        _vLeft = GetSystemMetrics(76);  // SM_XVIRTUALSCREEN
        _vTop = GetSystemMetrics(77);   // SM_YVIRTUALSCREEN
        _vWidth = Math.Max(320, GetSystemMetrics(78));  // SM_CXVIRTUALSCREEN
        _vHeight = Math.Max(240, GetSystemMetrics(79)); // SM_CYVIRTUALSCREEN
    }

    private void RenderAndManageLoop()
    {
        if (_disposed) return;

        int markCount;
        lock (_lock)
        {
            markCount = _marks.Count;
        }

        if (markCount == 0 || !_visible || _paused)
        {
            StopAnimationTimer();
            _staleWatch.Stop();
            if (_hwnd != IntPtr.Zero)
            {
                ShowWindow(_hwnd, SwHide);
            }
            return;
        }

        EnsureWindow();
        if (_hwnd == IntPtr.Zero) return;

        UpdateVirtualScreenBounds();
        if (!EnsureDibBuffer(_vWidth, _vHeight)) return;

        bool anyAnimating = RenderFrame();

        SetWindowPos(_hwnd, HwndTopmost, _vLeft, _vTop, _vWidth, _vHeight, SwpNoActivate | SwpShowWindow);
        ShowWindow(_hwnd, SwShowNoActivate);

        if (_staleWatchEnabled)
        {
            _staleWatch.Start();
        }

        if (anyAnimating)
        {
            StartAnimationTimer();
        }
        else
        {
            StopAnimationTimer();
        }
    }

    private void StartAnimationTimer()
    {
        if (!_timerRunning && _hwnd != IntPtr.Zero)
        {
            SetTimer(_hwnd, TimerId, TimerIntervalMs, IntPtr.Zero);
            _timerRunning = true;
        }
    }

    private void StopAnimationTimer()
    {
        if (_timerRunning && _hwnd != IntPtr.Zero)
        {
            KillTimer(_hwnd, TimerId);
            _timerRunning = false;
        }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WmEraseBkgnd:
                return new IntPtr(1);

            case WmTimer when wParam == (IntPtr)TimerId:
                RenderAndManageLoop();
                return IntPtr.Zero;

            case WmRenderRequest:
                RenderAndManageLoop();
                return IntPtr.Zero;

            case WmStaleClear:
                ClearAll();
                return IntPtr.Zero;
        }

        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private bool RenderFrame()
    {
        if (_skSurface == null || _hwnd == IntPtr.Zero) return false;

        List<OverlayMark> snapshot;
        lock (_lock)
        {
            snapshot = new List<OverlayMark>(_marks);
        }

        var canvas = _skSurface.Canvas;
        canvas.Clear(SKColors.Transparent);

        long now = Stopwatch.GetTimestamp();
        double freq = Stopwatch.Frequency;
        bool anyAnimating = false;

        canvas.Save();
        canvas.Translate(-_vLeft, -_vTop);

        foreach (var mark in snapshot)
        {
            float elapsed = (float)((now - mark.CreatedTimestamp) / freq);
            if (elapsed < SpringDurationSec)
            {
                anyAnimating = true;
            }

            float spring = ComputeSpringPopIn(elapsed, SpringDurationSec);
            float alpha = Math.Clamp(elapsed / 0.10f, 0f, 1f);

            switch (mark.Kind)
            {
                case MarkKind.Pen:
                    DrawStrokeMark(canvas, mark, spring, alpha, isMarker: false);
                    break;
                case MarkKind.Marker:
                    DrawStrokeMark(canvas, mark, spring, alpha, isMarker: true);
                    break;
                case MarkKind.Ring:
                    DrawRingMark(canvas, mark, spring, alpha);
                    break;
                case MarkKind.Box:
                    DrawBoxMark(canvas, mark, spring, alpha);
                    break;
                case MarkKind.Arrow:
                    DrawArrowMark(canvas, mark, spring, alpha);
                    break;
                case MarkKind.Label:
                    DrawLabelMark(canvas, mark, spring, alpha);
                    break;
            }
        }

        canvas.Restore();
        canvas.Flush();

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc != IntPtr.Zero)
        {
            try
            {
                var size = new SIZE { cx = _vWidth, cy = _vHeight };
                var srcPt = new POINT { x = 0, y = 0 };
                var dstPt = new POINT { x = _vLeft, y = _vTop };
                var blend = new BLENDFUNCTION
                {
                    BlendOp = AcSrcOver,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = AcSrcAlpha,
                };
                UpdateLayeredWindow(_hwnd, screenDc, ref dstPt, ref size, _memDc, ref srcPt, 0, ref blend, UlwAlpha);
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        return anyAnimating;
    }

    private static float ComputeSpringPopIn(float elapsedSec, float durationSec)
    {
        if (elapsedSec <= 0f) return 0f;
        if (elapsedSec >= durationSec) return 1f;
        float t = elapsedSec / durationSec;
        return 1f - MathF.Exp(-7.5f * t) * MathF.Cos(11.5f * t);
    }

    private static SKColor ScaleAlpha(SKColor c, float factor)
    {
        byte a = (byte)Math.Clamp((int)MathF.Round(c.Alpha * factor), 0, 255);
        return new SKColor(c.Red, c.Green, c.Blue, a);
    }

    private static void DrawStrokeMark(SKCanvas canvas, OverlayMark mark, float spring, float alpha, bool isMarker)
    {
        var pts = mark.Points;
        if (pts == null || pts.Length == 0) return;

        using var path = BuildCatmullRomPath(pts);

        // Compute centroid for subtle spring pop-in scale
        float minX = pts[0].X, maxX = pts[0].X;
        float minY = pts[0].Y, maxY = pts[0].Y;
        for (int i = 1; i < pts.Length; i++)
        {
            if (pts[i].X < minX) minX = pts[i].X;
            if (pts[i].X > maxX) maxX = pts[i].X;
            if (pts[i].Y < minY) minY = pts[i].Y;
            if (pts[i].Y > maxY) maxY = pts[i].Y;
        }
        float cx = (minX + maxX) * 0.5f;
        float cy = (minY + maxY) * 0.5f;

        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.Scale(spring, spring);
        canvas.Translate(-cx, -cy);

        if (pts.Length == 1)
        {
            using var dotPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = ScaleAlpha(mark.Color, alpha * (isMarker ? 0.35f : 1f)),
            };
            canvas.DrawCircle(pts[0], mark.Thickness * 0.5f, dotPaint);
            canvas.Restore();
            return;
        }

        if (isMarker)
        {
            using var markerPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = mark.Thickness,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Color = ScaleAlpha(mark.Color, alpha * 0.35f),
            };
            canvas.DrawPath(path, markerPaint);
        }
        else
        {
            using var haloPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = mark.Thickness + 2.5f,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Color = new SKColor(0, 0, 0, (byte)(90 * alpha)),
            };
            canvas.DrawPath(path, haloPaint);

            using var penPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = mark.Thickness,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Color = ScaleAlpha(mark.Color, alpha),
            };
            canvas.DrawPath(path, penPaint);
        }

        canvas.Restore();
    }

    internal static SKPath BuildCatmullRomPath(IReadOnlyList<SKPoint> points)
    {
        var path = new SKPath();
        if (points.Count == 0) return path;

        path.MoveTo(points[0]);
        if (points.Count == 1) return path;
        if (points.Count == 2)
        {
            path.LineTo(points[1]);
            return path;
        }

        for (int i = 0; i < points.Count - 1; i++)
        {
            var p0 = points[Math.Max(0, i - 1)];
            var p1 = points[i];
            var p2 = points[i + 1];
            var p3 = points[Math.Min(points.Count - 1, i + 2)];

            var cp1 = new SKPoint(
                p1.X + (p2.X - p0.X) / 6f,
                p1.Y + (p2.Y - p0.Y) / 6f);
            var cp2 = new SKPoint(
                p2.X - (p3.X - p1.X) / 6f,
                p2.Y - (p3.Y - p1.Y) / 6f);

            path.CubicTo(cp1, cp2, p2);
        }

        return path;
    }

    private static void DrawRingMark(SKCanvas canvas, OverlayMark mark, float spring, float alpha)
    {
        float r = MathF.Max(1f, mark.Radius * spring);

        using var halo = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = mark.Thickness + 4f,
            Color = ScaleAlpha(mark.Color, alpha * 0.25f),
        };
        canvas.DrawCircle(mark.X, mark.Y, r, halo);

        using var stroke = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = mark.Thickness,
            Color = ScaleAlpha(mark.Color, alpha),
        };
        canvas.DrawCircle(mark.X, mark.Y, r, stroke);
    }

    private static void DrawBoxMark(SKCanvas canvas, OverlayMark mark, float spring, float alpha)
    {
        float cx = mark.X + mark.Width * 0.5f;
        float cy = mark.Y + mark.Height * 0.5f;

        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.Scale(spring, spring);
        canvas.Translate(-cx, -cy);

        var rect = new SKRect(mark.X, mark.Y, mark.X + mark.Width, mark.Y + mark.Height);
        var rr = new SKRoundRect(rect, 8f, 8f);

        using var fill = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = ScaleAlpha(mark.Color, alpha * 0.12f),
        };
        canvas.DrawRoundRect(rr, fill);

        using var outerHalo = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = mark.Thickness + 3f,
            Color = new SKColor(0, 0, 0, (byte)(80 * alpha)),
        };
        canvas.DrawRoundRect(rr, outerHalo);

        using var border = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = mark.Thickness,
            Color = ScaleAlpha(mark.Color, alpha),
        };
        canvas.DrawRoundRect(rr, border);

        if (!string.IsNullOrWhiteSpace(mark.Text))
        {
            float labelY = mark.Y >= 34f ? mark.Y - 30f : mark.Y + 6f;
            float labelX = mark.X + (mark.Y >= 34f ? 0f : 6f);
            DrawPillBadge(canvas, labelX, labelY, mark.Text!, mark.Color, alpha);
        }

        canvas.Restore();
    }

    private static void DrawArrowMark(SKCanvas canvas, OverlayMark mark, float spring, float alpha)
    {
        float dx = mark.X2 - mark.X;
        float dy = mark.Y2 - mark.Y;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 1f) return;

        float progress = Math.Clamp(spring, 0f, 1.08f);
        float tipX = mark.X + dx * progress;
        float tipY = mark.Y + dy * progress;

        float angle = MathF.Atan2(dy, dx);
        float headLen = MathF.Max(11f, mark.Thickness * 4.2f);
        float spread = MathF.PI / 6f;

        float shaftEndX = tipX - MathF.Cos(angle) * (headLen * 0.55f);
        float shaftEndY = tipY - MathF.Sin(angle) * (headLen * 0.55f);

        using var haloShaft = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = mark.Thickness + 3f,
            StrokeCap = SKStrokeCap.Round,
            Color = new SKColor(0, 0, 0, (byte)(90 * alpha)),
        };
        canvas.DrawLine(mark.X, mark.Y, shaftEndX, shaftEndY, haloShaft);

        using var shaft = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = mark.Thickness,
            StrokeCap = SKStrokeCap.Round,
            Color = ScaleAlpha(mark.Color, alpha),
        };
        canvas.DrawLine(mark.X, mark.Y, shaftEndX, shaftEndY, shaft);

        using var headPath = new SKPath();
        headPath.MoveTo(tipX, tipY);
        headPath.LineTo(
            tipX - headLen * MathF.Cos(angle - spread),
            tipY - headLen * MathF.Sin(angle - spread));
        headPath.LineTo(
            tipX - headLen * MathF.Cos(angle + spread),
            tipY - headLen * MathF.Sin(angle + spread));
        headPath.Close();

        using var headHalo = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.5f,
            StrokeJoin = SKStrokeJoin.Round,
            Color = new SKColor(0, 0, 0, (byte)(90 * alpha)),
        };
        canvas.DrawPath(headPath, headHalo);

        using var headFill = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = ScaleAlpha(mark.Color, alpha),
        };
        canvas.DrawPath(headPath, headFill);
    }

    private static void DrawLabelMark(SKCanvas canvas, OverlayMark mark, float spring, float alpha)
    {
        if (string.IsNullOrWhiteSpace(mark.Text)) return;

        canvas.Save();
        canvas.Translate(mark.X, mark.Y);
        canvas.Scale(spring, spring);
        canvas.Translate(-mark.X, -mark.Y);

        DrawPillBadge(canvas, mark.X, mark.Y, mark.Text!, mark.Color, alpha);
        canvas.Restore();
    }

    private static void DrawPillBadge(SKCanvas canvas, float x, float y, string text, SKColor accent, float alpha)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        using var font = new SKFont(LabelTypeface, 13f);
        var metrics = font.Metrics;
        float lineHeight = MathF.Ceiling(metrics.Descent - metrics.Ascent + 3f);

        float maxW = 0f;
        foreach (var line in lines)
        {
            float w = font.MeasureText(line);
            if (w > maxW) maxW = w;
        }

        const float padX = 10f;
        const float padY = 6f;
        float boxW = maxW + padX * 2f;
        float boxH = lines.Length * lineHeight + padY * 2f - 2f;

        var rect = new SKRect(x, y, x + boxW, y + boxH);
        var rr = new SKRoundRect(rect, 8f, 8f);

        using var bg = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Color = new SKColor(20, 20, 24, (byte)(232 * alpha)),
        };
        canvas.DrawRoundRect(rr, bg);

        using var border = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.25f,
            Color = ScaleAlpha(accent, alpha * 0.9f),
        };
        canvas.DrawRoundRect(rr, border);

        using var textPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(244, 244, 245, (byte)(255 * alpha)),
        };

        float textY = y + padY - metrics.Ascent;
        foreach (var line in lines)
        {
            canvas.DrawText(line, x + padX, textY, SKTextAlign.Left, font, textPaint);
            textY += lineHeight;
        }
    }

    private bool EnsureDibBuffer(int w, int h)
    {
        if (_memDc != IntPtr.Zero && _dibW == w && _dibH == h && _skSurface != null)
        {
            return true;
        }

        ReleaseDibBuffer();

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
            ReleaseDibBuffer();
            return false;
        }

        _dibOldBmp = SelectObject(_memDc, _dibBmp);
        var skInfo = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        _skSurface = SKSurface.Create(skInfo, _dibBits, w * 4);
        if (_skSurface == null)
        {
            ReleaseDibBuffer();
            return false;
        }

        _dibW = w;
        _dibH = h;
        return true;
    }

    private void ReleaseDibBuffer()
    {
        _skSurface?.Dispose();
        _skSurface = null;

        if (_memDc != IntPtr.Zero && _dibOldBmp != IntPtr.Zero)
        {
            SelectObject(_memDc, _dibOldBmp);
            _dibOldBmp = IntPtr.Zero;
        }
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
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _staleWatch.Dispose();
        StopAnimationTimer();

        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        ReleaseDibBuffer();
        _wndProc = null;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int cbSize;
        public int style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int exStyle, string cls, string title, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr SetTimer(IntPtr hWnd, int nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hWnd, int nIDEvent);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
