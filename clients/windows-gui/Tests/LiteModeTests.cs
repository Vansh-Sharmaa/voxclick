using System;
using System.IO;
using FluentAssertions;
using VoxClick.Windows;
using Xunit;

namespace VoxClick.Windows.Tests;

public class LiteModeTests
{
    [Fact]
    public void SettingsManager_persists_liteMode_round_trip()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"voxclick-litemode-{Guid.NewGuid():N}.json");
        try
        {
            var settings = new SettingsManager(tempFile);
            settings.GetBool("liteMode", false).Should().BeFalse();

            settings.Set("liteMode", true);
            var reloaded = new SettingsManager(tempFile);
            reloaded.GetBool("liteMode", false).Should().BeTrue();

            reloaded.Set("liteMode", false);
            new SettingsManager(tempFile).GetBool("liteMode", false).Should().BeFalse();
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}
