using System;
using System.IO;
using Xunit;
using FluentAssertions;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class EngineHandshakeTests
{
    [Fact]
    public void HandshakePaths_IncludesLegacyVoxClickDataDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var expected = Path.Combine(localAppData, "VoxClick", "engine.json");
        EngineProcessManager.HandshakePaths().Should().Contain(expected);
    }

    [Fact]
    public void LocateBinary_AcceptsLegacyVoxClickEngineName()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"voxclick-engine-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var exe = Path.Combine(dir, "voxclick-windows.exe");
        File.WriteAllText(exe, "stub");
        var previous = Environment.GetEnvironmentVariable("VOXCLICK_ENGINE");
        try
        {
            Environment.SetEnvironmentVariable("VOXCLICK_ENGINE", exe);
            EngineProcessManager.LocateBinary().Should().Be(Path.GetFullPath(exe));
        }
        finally
        {
            Environment.SetEnvironmentVariable("VOXCLICK_ENGINE", previous);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void HandshakePaths_IncludesEngineExecutableDirectoryAsFallback()
    {
        // When user data and temp are denied, the engine writes engine.json
        // beside its own binary; the GUI must look there too.
        var dir = Path.Combine(Path.GetTempPath(), $"voxclick-handshake-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var exe = Path.Combine(dir, "voxclick-windows.exe");
        File.WriteAllText(exe, "stub");
        var previous = Environment.GetEnvironmentVariable("VOXCLICK_ENGINE");
        try
        {
            Environment.SetEnvironmentVariable("VOXCLICK_ENGINE", exe);
            var expected = Path.Combine(dir, "engine.json");
            EngineProcessManager.HandshakePaths().Should().Contain(expected);
        }
        finally
        {
            Environment.SetEnvironmentVariable("VOXCLICK_ENGINE", previous);
            Directory.Delete(dir, recursive: true);
        }
    }
}
