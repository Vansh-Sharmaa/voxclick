using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace VoxClick.Windows;

/// <summary>
/// Zero-latency pre-recorded WAV cue bank for instant spoken confirmations.
/// Plays short status cues and common single-phrase replies (&lt;20ms) via winmm PlaySoundW
/// without spinning up Kokoro, Azure, or System.Speech synthesis.
/// </summary>
public sealed class AudioCueBank
{
    private readonly Dictionary<string, string> _cueFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _phraseFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _sfxFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _sfxLock = new();
    private const int SfxSampleRate = 44100;

    /// <summary>Built-in synthesized micro SFX (no manifest entry required).</summary>
    public static readonly string[] MicroSfxNames = { "whoosh", "tuck", "page-turn", "sparkle", "ding", "nope" };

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

    /// <summary>
    /// Plays an ultra-low-latency synthesized micro SFX: whoosh, tuck,
    /// page-turn, sparkle, ding or nope. Waveforms are generated on first use
    /// as tiny 16-bit mono PCM WAVs and cached under the app data dir so
    /// subsequent plays go straight through the existing winmm PlaySound path.
    /// </summary>
    public bool TryPlaySfx(string name)
    {
        var key = NormalizeSfxName(name);
        if (key == null) return false;
        var path = GetOrCreateSfxFile(key);
        if (string.IsNullOrEmpty(path)) return false;
        return PlayFile(path);
    }

    private static string? NormalizeSfxName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var key = name.Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-');
        return key switch
        {
            "whoosh" => "whoosh",
            "tuck" or "collapse" or "compact" => "tuck",
            "page-turn" or "pageturn" or "page" or "tab" => "page-turn",
            "sparkle" or "chime" => "sparkle",
            "ding" or "bell" or "done" => "ding",
            "nope" or "deny" or "refused" or "error" => "nope",
            _ => null,
        };
    }

    private string? GetOrCreateSfxFile(string key)
    {
        lock (_sfxLock)
        {
            if (_sfxFiles.TryGetValue(key, out var cached) && File.Exists(cached)) return cached;
        }

        try
        {
            var dir = Path.Combine(AppPaths.DataDirectory, "sfx-cache");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, key + "-v1.wav");
            if (!File.Exists(path) || new FileInfo(path).Length <= 44)
            {
                var samples = SynthesizeSfx(key);
                WriteSfxWav(path, samples);
            }
            lock (_sfxLock)
            {
                _sfxFiles[key] = path;
            }
            return path;
        }
        catch
        {
            return null;
        }
    }

    private static float[] SynthesizeSfx(string key)
    {
        return key switch
        {
            "whoosh" => SynthWhoosh(),
            "tuck" => SynthTuck(),
            "page-turn" => SynthPageTurn(),
            "sparkle" => SynthSparkle(),
            "ding" => SynthDing(),
            _ => SynthNope(),
        };
    }

    private static float[] SynthWhoosh()
    {
        const double dur = 0.18;
        var n = (int)(SfxSampleRate * dur);
        var buf = new float[n];
        var noise = new Lcg(0x51A7);
        var lp = 0.0;
        for (var i = 0; i < n; i++)
        {
            var t = i / (double)n;
            var cutoff = 0.04 + 0.30 * t * t; // band opens as the air passes
            var white = noise.NextFloat() * 2f - 1f;
            lp += (white - lp) * cutoff;
            var env = Math.Pow(Math.Sin(Math.PI * t), 1.7);
            buf[i] = (float)(lp * env * 0.62);
        }
        return buf;
    }

    private static float[] SynthTuck()
    {
        const double dur = 0.095;
        var n = (int)(SfxSampleRate * dur);
        var buf = new float[n];
        var phase = 0.0;
        for (var i = 0; i < n; i++)
        {
            var t = i / (double)SfxSampleRate;
            var tt = i / (double)n;
            var freq = 640.0 - 430.0 * Math.Pow(tt, 0.55);
            phase += 2.0 * Math.PI * freq / SfxSampleRate;
            var env = Math.Exp(-t * 34.0) * (1.0 - tt * 0.2);
            var click = i < 40 ? (1.0 - i / 40.0) * 0.25 : 0.0;
            buf[i] = (float)((Math.Sin(phase) * env + click) * 0.55);
        }
        return buf;
    }

    private static float[] SynthPageTurn()
    {
        const double dur = 0.145;
        var n = (int)(SfxSampleRate * dur);
        var buf = new float[n];
        var noise = new Lcg(0x9E37);
        var prev = 0.0;
        var hp = 0.0;
        for (var i = 0; i < n; i++)
        {
            var t = i / (double)n;
            var white = noise.NextFloat() * 2f - 1f;
            hp = 0.72 * (hp + white - prev); // bright papery high-pass
            prev = white;
            var burst1 = Math.Exp(-Math.Pow((t - 0.22) / 0.18, 2.0));
            var burst2 = Math.Exp(-Math.Pow((t - 0.72) / 0.20, 2.0)) * 0.8;
            var tone = Math.Sin(2.0 * Math.PI * 780.0 * (i / (double)SfxSampleRate)) * 0.08 * burst1;
            buf[i] = (float)((hp * (burst1 + burst2) * 0.34 + tone) * 0.55);
        }
        return buf;
    }

    private static float[] SynthSparkle()
    {
        const double dur = 0.24;
        var n = (int)(SfxSampleRate * dur);
        var buf = new float[n];
        double[] freqs = { 1760.0, 2349.3, 3136.0 };
        double[] starts = { 0.0, 0.055, 0.110 };
        for (var p = 0; p < freqs.Length; p++)
        {
            var start = (int)(starts[p] * SfxSampleRate);
            var amp = 0.26 - p * 0.03;
            for (var i = start; i < n; i++)
            {
                var t = (i - start) / (double)SfxSampleRate;
                var env = Math.Exp(-t * 22.0) * Math.Min(1.0, t * 900.0);
                buf[i] += (float)(Math.Sin(2.0 * Math.PI * freqs[p] * t) * env * amp);
            }
        }
        return buf;
    }

    private static float[] SynthDing()
    {
        const double dur = 0.32;
        var n = (int)(SfxSampleRate * dur);
        var buf = new float[n];
        for (var i = 0; i < n; i++)
        {
            var t = i / (double)SfxSampleRate;
            var attack = Math.Min(1.0, t * 1400.0);
            var f1 = Math.Sin(2.0 * Math.PI * 1318.5 * t) * Math.Exp(-t * 11.0) * 0.30;
            var f2 = Math.Sin(2.0 * Math.PI * 2637.0 * t) * Math.Exp(-t * 17.0) * 0.14;
            var f3 = Math.Sin(2.0 * Math.PI * 3955.5 * t) * Math.Exp(-t * 26.0) * 0.06;
            buf[i] = (float)((f1 + f2 + f3) * attack);
        }
        return buf;
    }

    private static float[] SynthNope()
    {
        const double dur = 0.17;
        var n = (int)(SfxSampleRate * dur);
        var buf = new float[n];
        var phase = 0.0;
        for (var i = 0; i < n; i++)
        {
            var t = i / (double)SfxSampleRate;
            var half = i < n / 2;
            var freq = half ? 246.9 : 185.0;
            phase += 2.0 * Math.PI * freq / SfxSampleRate;
            // Soft triangle-ish tone, tiny gap between the two syllables.
            var triangle = Math.Asin(Math.Sin(phase)) * (2.0 / Math.PI);
            var env = Math.Exp(-t * 14.0) * Math.Min(1.0, t * 700.0);
            var gap = Math.Abs(i - n / 2) < 90 ? 0.25 : 1.0;
            buf[i] = (float)(triangle * env * gap * 0.34);
        }
        return buf;
    }

    private static void WriteSfxWav(string path, float[] samples)
    {
        var tmp = path + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var bw = new BinaryWriter(fs, System.Text.Encoding.ASCII))
            {
                var dataLen = samples.Length * 2;
                bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + dataLen);
                bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16);
                bw.Write((short)1);          // PCM
                bw.Write((short)1);          // mono
                bw.Write(SfxSampleRate);
                bw.Write(SfxSampleRate * 2); // byte rate
                bw.Write((short)2);          // block align
                bw.Write((short)16);         // bits per sample
                bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
                bw.Write(dataLen);
                foreach (var s in samples)
                {
                    var clamped = Math.Clamp(s, -1f, 1f);
                    bw.Write((short)Math.Round(clamped * 32767f));
                }
            }
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    private struct Lcg
    {
        private uint _state;
        public Lcg(uint seed) => _state = seed == 0 ? 0x1234567u : seed;
        public float NextFloat()
        {
            _state = _state * 1664525u + 1013904223u;
            return (_state >> 8) / 16777216f;
        }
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
