using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;

namespace VoxClick.Windows;

public sealed record NowPlayingInfo(string Title, string Artist, bool IsPlaying, string? SyncedLyrics = null);

/// <summary>
/// Reads active Windows media playback via WinRT GlobalSystemMediaTransportControls
/// and optionally fetches synced lyrics from LRCLIB (no user/audio data sent).
/// </summary>
public static class NowPlayingService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    public static async Task<NowPlayingInfo?> GetCurrentAsync(bool fetchLyrics = false, CancellationToken ct = default)
    {
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = mgr?.GetCurrentSession();
            if (session == null) return null;

            var props = await session.TryGetMediaPropertiesAsync();
            var playback = session.GetPlaybackInfo();
            var title = props?.Title?.Trim() ?? "";
            var artist = props?.Artist?.Trim() ?? "";
            if (string.IsNullOrEmpty(title)) return null;

            var isPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            string? lyrics = null;
            if (fetchLyrics && !string.IsNullOrEmpty(artist))
            {
                lyrics = await TryFetchLrclibAsync(title, artist, ct);
            }
            return new NowPlayingInfo(title, artist, isPlaying, lyrics);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> TryFetchLrclibAsync(string title, string artist, CancellationToken ct)
    {
        try
        {
            var url = $"https://lrclib.net/api/get?track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("syncedLyrics", out var synced) && synced.ValueKind == JsonValueKind.String)
            {
                return synced.GetString();
            }
            if (doc.RootElement.TryGetProperty("plainLyrics", out var plain) && plain.ValueKind == JsonValueKind.String)
            {
                return plain.GetString();
            }
        }
        catch
        {
            // Non-fatal.
        }
        return null;
    }
}
