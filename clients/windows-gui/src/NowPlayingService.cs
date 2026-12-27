using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace VoxClick.Windows;

public sealed record NowPlayingInfo(
    string Title,
    string Artist,
    bool IsPlaying,
    string? SyncedLyrics = null,
    byte[]? ThumbnailBytes = null,
    string Album = "",
    double PositionSeconds = 0,
    double DurationSeconds = 0,
    DateTimeOffset? TimelineUpdatedAt = null);

/// <summary>
/// Reads active Windows media playback via WinRT GlobalSystemMediaTransportControls
/// and optionally fetches synced lyrics from LRCLIB (no user/audio data sent).
/// </summary>
public static class NowPlayingService
{
    public static async Task<NowPlayingInfo?> GetCurrentAsync(bool fetchLyrics = false, CancellationToken ct = default)
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = mgr?.GetCurrentSession();
            if (session == null) return null;

            var props = await session.TryGetMediaPropertiesAsync();
            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();
            var title = props?.Title?.Trim() ?? "";
            var artist = props?.Artist?.Trim() ?? "";
            var album = props?.AlbumTitle?.Trim() ?? "";
            if (string.IsNullOrEmpty(title)) return null;

            var isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            var durationSec = timeline != null ? Math.Max(0, (timeline.EndTime - timeline.StartTime).TotalSeconds) : 0;
            var posSec = timeline != null ? Math.Max(0, (timeline.Position - timeline.StartTime).TotalSeconds) : 0;
            DateTimeOffset? updatedAt = timeline != null && timeline.LastUpdatedTime != default
                ? timeline.LastUpdatedTime
                : null;

            string? lyrics = null;
            if (fetchLyrics)
            {
                lyrics = await LyricsService.GetSyncedLrcAsync(title, artist, album, durationSec, ct);
            }
            byte[]? thumbBytes = null;
            if (props?.Thumbnail != null)
            {
                try
                {
                    using var stream = await props.Thumbnail.OpenReadAsync();
                    using var netStream = stream.AsStreamForRead();
                    using var ms = new MemoryStream();
                    await netStream.CopyToAsync(ms, ct);
                    if (ms.Length > 0) thumbBytes = ms.ToArray();
                }
                catch { }
            }

            return new NowPlayingInfo(title, artist, isPlaying, lyrics, thumbBytes, album, posSec, durationSec, updatedAt);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<bool> TogglePlayPauseAsync()
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = mgr?.GetCurrentSession();
            return session != null && await session.TryTogglePlayPauseAsync();
        }
        catch { return false; }
    }

    public static async Task<bool> NextTrackAsync()
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = mgr?.GetCurrentSession();
            return session != null && await session.TrySkipNextAsync();
        }
        catch { return false; }
    }

    public static async Task<bool> PreviousTrackAsync()
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = mgr?.GetCurrentSession();
            return session != null && await session.TrySkipPreviousAsync();
        }
        catch { return false; }
    }

    public static async Task<bool> TrySeekAsync(double positionSeconds)
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = mgr?.GetCurrentSession();
            if (session == null) return false;
            var timeline = session.GetTimelineProperties();
            var startTicks = timeline?.StartTime.Ticks ?? 0L;
            var targetTicks = startTicks + TimeSpan.FromSeconds(Math.Max(0, positionSeconds)).Ticks;
            return await session.TryChangePlaybackPositionAsync(targetTicks);
        }
        catch { return false; }
    }
}
