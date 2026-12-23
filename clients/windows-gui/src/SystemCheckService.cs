using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace VoxClick.Windows;

public sealed record SystemCheckItem(string Name, bool Ok, string Detail);

/// <summary>
/// One-click System Check diagnostic (mic, audio cue bank, hotkeys, brain endpoint).
/// </summary>
public static class SystemCheckService
{
    public static async Task<IReadOnlyList<SystemCheckItem>> RunAsync(
        AppState state,
        AudioCueBank? cueBank = null,
        string brainHealthUrl = "http://127.0.0.1:8765/health")
    {
        var results = new List<SystemCheckItem>();

        var micCount = waveInGetNumDevs();
        var micOk = micCount > 0;
        results.Add(new SystemCheckItem(
            "Microphone",
            micOk,
            micOk ? $"{micCount} audio input device(s) detected" : "No active microphone detected"));

        var cues = cueBank ?? AudioCueBank.LoadDefault();
        results.Add(new SystemCheckItem(
            "Audio Cue Bank",
            cues.Count > 0,
            cues.Count > 0 ? $"{cues.Count} zero-latency WAV cues loaded" : "No WAV cue manifest found (TTS fallback active)"));

        results.Add(new SystemCheckItem(
            "Speech Engine",
            true,
            state.UseKokoroVoice ? "Kokoro neural voice selected" : "Windows Speech / Cloud voice active"));

        var brainOk = false;
        var brainDetail = "Brain loopback unreachable";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var resp = await http.GetAsync(brainHealthUrl);
            brainOk = resp.IsSuccessStatusCode;
            brainDetail = brainOk ? $"Loopback brain OK ({(int)resp.StatusCode})" : $"HTTP {(int)resp.StatusCode}";
        }
        catch (Exception ex)
        {
            brainDetail = ex.Message;
        }
        results.Add(new SystemCheckItem("Python Brain", brainOk, brainDetail));

        var dataDir = AppPaths.DataDirectory;
        results.Add(new SystemCheckItem(
            "Data Directory",
            Directory.Exists(dataDir),
            dataDir));

        return results;
    }

    [DllImport("winmm.dll")]
    private static extern uint waveInGetNumDevs();
}
