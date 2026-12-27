using System.Collections.Generic;
using FluentAssertions;
using VoxClick.Windows;
using Xunit;

namespace VoxClick.Windows.Tests;

public sealed class SystemServicesTests
{
    [Fact]
    public void MusicDuckingService_BeginAndEndDuck_LowersAndSmoothlyRestoresVolume()
    {
        var currentVolume = 0.80;
        var muted = false;
        var writes = new List<double>();
        var sleeps = new List<int>();

        var service = new MusicDuckingService.MusicDuckingEngine(
            readState: () => (true, currentVolume, muted),
            writeVolume: v =>
            {
                writes.Add(v);
                currentVolume = v;
                return true;
            },
            sleep: ms => sleeps.Add(ms),
            restoreSteps: 4,
            restoreStepDelayMs: 15);

        service.IsDucked.Should().BeFalse();

        service.BeginDuck();
        service.IsDucked.Should().BeTrue();
        currentVolume.Should().BeApproximately(0.36, 0.001);
        writes.Should().HaveCount(1);

        // Idempotent while already ducked
        service.BeginDuck();
        writes.Should().HaveCount(1);

        service.EndDuck();
        service.IsDucked.Should().BeFalse();
        currentVolume.Should().BeApproximately(0.80, 0.001);
        writes.Should().HaveCount(5);
        sleeps.Should().Equal(15, 15, 15);
    }

    [Fact]
    public void MusicDuckingService_SkipsDuckWhenMutedOrQuiet()
    {
        var writes = new List<double>();
        var mutedService = new MusicDuckingService.MusicDuckingEngine(
            () => (true, 0.80, true),
            v => { writes.Add(v); return true; },
            _ => { });

        mutedService.BeginDuck();
        mutedService.IsDucked.Should().BeFalse();
        writes.Should().BeEmpty();

        var quietService = new MusicDuckingService.MusicDuckingEngine(
            () => (true, 0.12, false),
            v => { writes.Add(v); return true; },
            _ => { });

        quietService.BeginDuck();
        quietService.IsDucked.Should().BeFalse();
        writes.Should().BeEmpty();
    }

    [Fact]
    public void SystemMonitorService_SkipsBaselineAndIgnoresDucking()
    {
        var volume = 0.70;
        var muted = false;
        var caps = false;

        var ducking = new MusicDuckingService.MusicDuckingEngine(
            () => (true, volume, muted),
            v => { volume = v; return true; },
            _ => { },
            restoreSteps: 2,
            restoreStepDelayMs: 0);

        var monitor = new SystemMonitorService(
            () => ducking.IsDucked,
            () => (true, volume, muted),
            () => caps);

        // Baseline poll returns null
        monitor.PollOnce().Should().BeNull();

        // Small jitter < 0.02 is ignored
        volume = 0.71;
        monitor.PollOnce().Should().BeNull();

        // Ducking lowers volume, monitor ignores it
        ducking.BeginDuck();
        monitor.PollOnce().Should().BeNull();

        // CapsLock still fires while ducked
        caps = true;
        var capsEvt = monitor.PollOnce();
        capsEvt.Should().NotBeNull();
        capsEvt!.Value.Kind.Should().Be("capslock");
        capsEvt.Value.Title.Should().Be("Caps Lock On");
        capsEvt.Value.Level01.Should().BeNull();

        // EndDuck restores 0.71; monitor should not emit a spurious popup
        ducking.EndDuck();
        monitor.PollOnce().Should().BeNull();

        // User volume change >= 0.02 fires
        volume = 0.50;
        var volEvt = monitor.PollOnce();
        volEvt.Should().NotBeNull();
        volEvt!.Value.Kind.Should().Be("volume");
        volEvt.Value.Level01.Should().BeApproximately(0.50, 0.001);

        // Mute toggle fires
        muted = true;
        var muteEvt = monitor.PollOnce();
        muteEvt.Should().NotBeNull();
        muteEvt!.Value.Kind.Should().Be("mute");
        muteEvt.Value.Title.Should().Be("Muted");
    }

    [Fact]
    public void NativeInput_TryRestoreClipboard_GuardsOnSequenceNumber()
    {
        uint seq = 42;
        NativeInput.GetClipboardSequenceNumberOverride = () => seq;
        try
        {
            var restored = false;
            NativeInput.CanRestoreClipboard(42).Should().BeTrue();
            NativeInput.TryRestoreClipboard(42, () => restored = true).Should().BeTrue();
            restored.Should().BeTrue();

            // External clipboard modification increments sequence number
            seq = 43;
            restored = false;
            NativeInput.CanRestoreClipboard(42).Should().BeFalse();
            NativeInput.TryRestoreClipboard(42, () => restored = true).Should().BeFalse();
            restored.Should().BeFalse();
        }
        finally
        {
            NativeInput.GetClipboardSequenceNumberOverride = null;
        }
    }
}
