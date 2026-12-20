using System;

namespace VoxClick.Windows;

/// <summary>
/// Decides whether a session that ended because the brain died should be
/// followed by an automatic reconnect.
///
/// The engine stays up after a brain death and waits for a new
/// <c>session.start</c>, so the app reconnects and carries on with the same
/// UI. But a brain that dies on every start would otherwise restart-storm:
/// after <see cref="MaxRestarts"/> deaths inside <see cref="Window"/> the app
/// stops retrying and says so. A session that stayed up for
/// <see cref="Healthy"/> clears the count, so an ordinary long-lived session
/// followed by one death is restarted without draining the budget of a crash
/// loop.
/// </summary>
public sealed class BrainRestartGuard
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Healthy = TimeSpan.FromSeconds(30);
    public const int MaxRestarts = 3;

    private int _restarts;
    private DateTime _windowStart = DateTime.MinValue;

    /// <summary>True when this death should be answered with a reconnect.</summary>
    public bool Allow(DateTime now)
    {
        if (now - _windowStart > Window)
        {
            _windowStart = now;
            _restarts = 0;
        }

        return ++_restarts <= MaxRestarts;
    }

    /// <summary>A session came up and has now lived this long; a session that
    /// stayed up is proof the brain starts, so the next death starts anew.</summary>
    public void Alive(TimeSpan lived)
    {
        if (lived >= Healthy)
        {
            Reset();
        }
    }

    public void Reset()
    {
        _restarts = 0;
        _windowStart = DateTime.MinValue;
    }

    public int Restarts => _restarts;
}