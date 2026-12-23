using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace VoxClick.Windows;

/// <summary>
/// Zero-latency pre-recorded WAV cue bank (inspired by HeyNixi's voice manifest).
/// Plays short status cues and common single-phrase replies (&lt;20ms) via winmm PlaySoundW
/// without spinning up Kokoro, Azure, or System.Speech synthesis.
/// </summary>
public sealed class AudioCueBank
{
    private readonly Dictionary<string, string> _cueFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _phraseFiles = new(StringComparer.OrdinalIgnoreCase);

    public static AudioCueBank LoadDefault()
    {
        var bank = new AudioCueBank();
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "assets", "voice", "manifest.json"),
            Path.Combine(baseDir, "..", "..", "..", "assets", "voice", "manifest.json"),
        };
        foreach (var path in candidates)
        {
            if (File.Exists(path))
            {
                bank.LoadFromManifest(path);
                break;
            }
        }
        return bank;
    }

    public int Count => _cueFiles.Count;

    public void LoadFromManifest(string manifestPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(manifestPath) ?? "";
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (!doc.RootElement.TryGetProperty("clips", out var clips) || clips.ValueKind != JsonValueKind.Object)
            {
                return;
            }
            foreach (var entry in clips.EnumerateObject())
            {
                var obj = entry.Value;
                if (!obj.TryGetProperty("file", out var fileProp)) continue;
                var rel = fileProp.GetString();
                if (string.IsNullOrWhiteSpace(rel)) continue;
                var full = Path.GetFullPath(Path.Combine(dir, rel));
                if (!File.Exists(full)) continue;
                _cueFiles[entry.Name] = full;
                if (obj.TryGetProperty("phrases", out var phrases) && phrases.ValueKind == JsonValueKind.Array)
                {
                    foreach (var p in phrases.EnumerateArray())
                    {
                        var text = Normalize(p.GetString());
                        if (!string.IsNullOrEmpty(text))
                        {
                            _phraseFiles[text] = full;
                        }
                    }
                }
            }
        }
        catch
        {
            // Non-fatal: TTS fallback remains available.
        }
    }

    public bool TryPlayCue(string cueName)
    {
        if (!_cueFiles.TryGetValue(cueName.Trim(), out var path)) return false;
        return PlayFile(path);
    }

    public bool TryPlayPhrase(string? text)
    {
        var key = Normalize(text);
        if (string.IsNullOrEmpty(key)) return false;
        if (!_phraseFiles.TryGetValue(key, out var path)) return false;
        return PlayFile(path);
    }

    private bool PlayFile(string path)
    {
        try
        {
            const uint SND_FILENAME = 0x00020000;
            const uint SND_ASYNC = 0x00000001;
            const uint SND_NODEFAULT = 0x00000002;
            return PlaySoundW(path, IntPtr.Zero, SND_FILENAME | SND_ASYNC | SND_NODEFAULT);
        }
        catch
        {
            return false;
        }
    }

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern bool PlaySoundW(string pszSound, IntPtr hmod, uint fdwSound);

    private static string Normalize(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? ""
            : text.Trim().TrimEnd('.', '!', '?').ToLowerInvariant();
}
