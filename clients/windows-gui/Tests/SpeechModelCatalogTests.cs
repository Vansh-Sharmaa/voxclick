using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using Xunit;

namespace VoxClick.Windows.Tests;

public sealed class SpeechModelCatalogTests
{
    [Fact]
    public void Catalog_offers_parakeet_canary_and_whisper_options()
    {
        var specs = SpeechModels.Catalog.Select(item => item.Spec).ToArray();
        specs.Should().Contain("parakeet:v3");
        specs.Should().Contain("canary:180m-flash");
        specs.Should().Contain("small");
        specs.Should().Contain("large-v3-turbo");
    }

    [Theory]
    [InlineData("parakeet:v3", true)]
    [InlineData("canary:180m-flash", true)]
    [InlineData("small", false)]
    [InlineData("large-v3-turbo", false)]
    public void Onnx_models_are_identified_by_family(string spec, bool expected)
    {
        LocalWhisperServer.IsOnnxModel(spec).Should().Be(expected);
    }

    [Theory]
    [InlineData("parakeet:v3", "parakeet:v3")]
    [InlineData("canary:180m-flash", "canary:180m-flash")]
    [InlineData("whisper:small", "small")]
    [InlineData("turbo", "large-v3-turbo")]
    public void Model_names_normalize_without_losing_new_families(string input, string expected)
    {
        LocalWhisperServer.NormalizeModel(input).Should().Be(expected);
    }

    [Fact]
    public void Empty_cache_reports_nothing_downloaded()
    {
        var dir = Path.Combine(Path.GetTempPath(), "voxclick-models-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            SpeechModels.IsDownloaded("parakeet:v3", dir).Should().BeFalse();
            SpeechModels.IsDownloaded("canary:180m-flash", dir).Should().BeFalse();
            SpeechModels.IsDownloaded("small", dir).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
