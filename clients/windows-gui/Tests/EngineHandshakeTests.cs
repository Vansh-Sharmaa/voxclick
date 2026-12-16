using System;
using System.IO;
using Xunit;
using FluentAssertions;
using Freefall.Windows;

namespace Freefall.Windows.Tests;

public class EngineHandshakeTests
{
    [Fact]
    public void HandshakePaths_IncludesEngineExecutableDirectoryAsFallback()
    {
        // When user data and temp are denied, the engine writes engine.json
        // beside its own binary; the GUI must look there too.
        var dir = Path.Combine(Path.GetTempPath(), $"freefall-handshake-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var exe = Path.Combine(dir, "freefall-windows.exe");
        File.WriteAllText(exe, "stub");
        var previous = Environment.GetEnvironmentVariable("FREEFALL_ENGINE");
        try
        {
            Environment.SetEnvironmentVariable("FREEFALL_ENGINE", exe);
            var expected = Path.Combine(dir, "engine.json");
            EngineProcessManager.HandshakePaths().Should().Contain(expected);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FREEFALL_ENGINE", previous);
            Directory.Delete(dir, recursive: true);
        }
    }
}
