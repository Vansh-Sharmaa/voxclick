using FluentAssertions;
using Xunit;
using Freefall.Windows;

namespace Freefall.Windows.Tests;

public class MicGuardrailTests
{
    [Fact]
    public void Watchdog_Releases_When_Capture_Dies()
    {
        WarmMicWatchdog.ShouldRelease(
            isActive: false, conversionFailed: false, msSinceLastChunk: 10).Should().BeTrue();
        WarmMicWatchdog.ShouldRelease(
            isActive: true, conversionFailed: true, msSinceLastChunk: 10).Should().BeTrue();
    }

    [Fact]
    public void Watchdog_Releases_When_Device_Stops_Delivering_Audio()
    {
        WarmMicWatchdog.ShouldRelease(
            isActive: true,
            conversionFailed: false,
            msSinceLastChunk: WarmMicWatchdog.StaleChunkMs).Should().BeTrue();

        WarmMicWatchdog.ShouldRelease(
            isActive: true,
            conversionFailed: false,
            msSinceLastChunk: WarmMicWatchdog.StaleChunkMs - 1).Should().BeFalse();
    }
}
