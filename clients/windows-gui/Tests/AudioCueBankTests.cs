using System;
using System.IO;
using FluentAssertions;
using Xunit;

namespace VoxClick.Windows.Tests;

public class AudioCueBankTests
{
    [Fact]
    public void LoadFromManifest_Loads_Clips_And_Matches_Normalized_Phrases()
    {
        var manifest = Path.GetFullPath(Path.Combine(
            Directory.GetCurrentDirectory(),
            "..", "..", "..", "assets", "voice", "manifest.json"));
        if (!File.Exists(manifest))
        {
            manifest = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory,
                "..", "..", "..", "assets", "voice", "manifest.json"));
        }

        var tempDir = string.Empty;
        if (!File.Exists(manifest))
        {
            tempDir = Path.Combine(Path.GetTempPath(), "voxclick-cue-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            foreach (var name in new[] { "done.wav", "listening.wav", "error.wav", "thinking.wav" })
            {
                File.WriteAllBytes(Path.Combine(tempDir, name), Array.Empty<byte>());
            }
            manifest = Path.Combine(tempDir, "manifest.json");
            File.WriteAllText(manifest, """
            {
              "clips": {
                "done": { "file": "done.wav", "phrases": ["All set."] },
                "listening": { "file": "listening.wav", "phrases": ["Listening."] },
                "error": { "file": "error.wav", "phrases": ["Something went wrong."] },
                "thinking": { "file": "thinking.wav", "phrases": ["Working on it."] }
              }
            }
            """);
        }

        try
        {
            var bank = new AudioCueBank();
            bank.LoadFromManifest(manifest);

            bank.Count.Should().BeGreaterThanOrEqualTo(4);
            bank.TryPlayCue("done").Should().BeTrue();
            bank.TryPlayPhrase("All set.").Should().BeTrue();
            bank.TryPlayPhrase("something completely unknown").Should().BeFalse();
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempDir) && Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
