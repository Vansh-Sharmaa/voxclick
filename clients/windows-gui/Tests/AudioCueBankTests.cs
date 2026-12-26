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

        var bank = new AudioCueBank();
        bank.LoadFromManifest(manifest);

        bank.Count.Should().BeGreaterThanOrEqualTo(4);
        bank.TryPlayCue("done").Should().BeTrue();
        bank.TryPlayPhrase("All set.").Should().BeTrue();
        bank.TryPlayPhrase("something completely unknown").Should().BeFalse();
    }
}
