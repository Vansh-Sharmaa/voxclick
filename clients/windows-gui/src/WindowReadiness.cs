using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>Pure window-title readiness rules shared by the foreground watcher and tests.</summary>
public static class WindowReadinessPolicy
{
    public static string[] NameTokens(string? launchedName) =>
        (launchedName ?? string.Empty).ToLowerInvariant()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 3)
            .ToArray();

    public static bool MatchesLaunched(string currentWindow, string? launchedName)
    {
        var current = (currentWindow ?? string.Empty).ToLowerInvariant();
        var tokens = NameTokens(launchedName);
        return tokens.Length == 0 || Array.Exists(tokens, t => current.Contains(t, StringComparison.Ordinal));
    }

    public static bool ShouldAccept(string beforeWindow, string currentWindow, string? launchedName)
    {
        if (string.Equals(beforeWindow, currentWindow, StringComparison.Ordinal)) return false;
        return MatchesLaunched(currentWindow, launchedName);
    }
}

/// <summary>
/// Event-driven foreground-window watcher backed by a single WinEvent hook
/// (EVENT_SYSTEM_FOREGROUND) instead of 20 ms polling. Waiters wake as soon as
/// the foreground window changes; a token/timeout completes them.
/// </summary>
internal static class ForegroundWatcher
{
    private const uint EventSystemForeground = 0x0003;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WineventSkipOwnProcess = 0x0002;

    private sealed class Waiter
    {
        public string BeforeWindow = "";
        public string? LaunchedName;
        public Func<string, bool>? Predicate;
        public TaskCompletionSource<bool> Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationTokenRegistration Registration;
    }

    private static readonly object Gate = new();
    private static readonly List<Waiter> Waiters = new();
    private static bool _started;
    private static bool _hookFailed;
    private static Thread? _thread;
    private static IntPtr _hook;
    private static WinEventDelegate? _callback;

    public static async Task<bool> WaitAsync(
        string beforeWindow,
        string? launchedName,
        Func<string, bool>? predicate,
        int timeoutMs,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var current = ActiveWindow.Describe();
        if (Satisfied(beforeWindow, launchedName, predicate, current)) return true;

        EnsureStarted();
        if (_hookFailed)
        {
            return await PollAsync(beforeWindow, launchedName, predicate, timeoutMs, token).ConfigureAwait(false);
        }

        var waiter = new Waiter
        {
            BeforeWindow = beforeWindow ?? string.Empty,
            LaunchedName = launchedName,
            Predicate = predicate,
        };
        lock (Gate) Waiters.Add(waiter);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(Math.Max(1, timeoutMs));
        waiter.Registration = cts.Token.Register(() => Complete(waiter, false));

        try
        {
            return await waiter.Tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            waiter.Registration.Dispose();
            lock (Gate) Waiters.Remove(waiter);
        }
    }

    public static Task<bool> WaitForForegroundAsync(
        string beforeWindow,
        string expectedTitle,
        int timeoutMs,
        CancellationToken token)
    {
        var tokens = (expectedTitle ?? string.Empty).ToLowerInvariant()
            .Split(new[] { ' ', '-', '—', '|', '·', '(', ')', ':', '/', '\\' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 4)
            .ToArray();
        return WaitAsync(
            beforeWindow,
            launchedName: null,
            predicate: current =>
            {
                if (string.Equals(current, beforeWindow, StringComparison.Ordinal)) return false;
                if (tokens.Length == 0) return true;
                var lower = current.ToLowerInvariant();
                return Array.Exists(tokens, t => lower.Contains(t, StringComparison.Ordinal));
            },
            timeoutMs,
            token);
    }

    private static bool Satisfied(string beforeWindow, string? launchedName, Func<string, bool>? predicate, string current)
    {
        if (predicate != null) return predicate(current);
        return WindowReadinessPolicy.ShouldAccept(beforeWindow, current, launchedName);
    }

    private static async Task<bool> PollAsync(
        string beforeWindow,
        string? launchedName,
        Func<string, bool>? predicate,
        int timeoutMs,
        CancellationToken token)
    {
        var start = Environment.TickCount64;
        while (Environment.TickCount64 - start < timeoutMs)
        {
            token.ThrowIfCancellationRequested();
            var current = ActiveWindow.Describe();
            if (Satisfied(beforeWindow, launchedName, predicate, current)) return true;
            await Task.Delay(20, token).ConfigureAwait(false);
        }
        return false;
    }

    private static void EnsureStarted()
    {
        lock (Gate)
        {
            if (_started) return;
            _started = true;
            _callback = OnWinEvent;
            _thread = new Thread(HookThread)
            {
                IsBackground = true,
                Name = "VoxClickForegroundWatcher",
            };
            _thread.Start();
        }
    }

    private static void HookThread()
    {
        try
        {
            _hook = SetWinEventHook(
                EventSystemForeground,
                EventSystemForeground,
                IntPtr.Zero,
                _callback!,
                0,
                0,
                WineventOutOfContext | WineventSkipOwnProcess);
            if (_hook == IntPtr.Zero)
            {
                _hookFailed = true;
                return;
            }

            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch
        {
            _hookFailed = true;
        }
    }

    private static void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (eventType != EventSystemForeground) return;
        string current;
        try { current = ActiveWindow.Describe(); }
        catch { return; }

        Waiter[] snapshot;
        lock (Gate) snapshot = Waiters.ToArray();
        foreach (var waiter in snapshot)
        {
            if (Satisfied(waiter.BeforeWindow, waiter.LaunchedName, waiter.Predicate, current))
            {
                Complete(waiter, true);
            }
        }
    }

    private static void Complete(Waiter waiter, bool ready)
    {
        if (waiter.Tcs.TrySetResult(ready))
        {
            lock (Gate) Waiters.Remove(waiter);
        }
    }

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);
}
