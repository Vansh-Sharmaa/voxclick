using System;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class NotchFeaturesTests
{
    [Fact]
    public void ReminderParser_Parses_Relative_And_Absolute_Reminders()
    {
        var now = new DateTimeOffset(2026, 12, 27, 14, 0, 0, TimeSpan.FromHours(5.5));

        NotchReminderParser.TryParse("remind me in 10 minutes to stretch", now, out var rel).Should().BeTrue();
        rel.DueAt.Should().Be(now.AddMinutes(10));
        rel.Title.Should().Be("stretch");

        NotchReminderParser.TryParse("remind me at 6:30 pm to call Mom", now, out var abs).Should().BeTrue();
        abs.DueAt.Hour.Should().Be(18);
        abs.DueAt.Minute.Should().Be(30);
        abs.Title.Should().Be("call Mom");
    }

    [Fact]
    public void DictationFormatter_Cleans_Fillers_And_Detects_ScratchThat()
    {
        DictationFormatter.IsScratchThat("Scratch that.").Should().BeTrue();
        DictationFormatter.IsScratchThat("undo that").Should().BeTrue();
        DictationFormatter.IsScratchThat("hello world").Should().BeFalse();

        DictationFormatter.Format("um hello there uh how are you", "Clean")
            .Should().Be("Hello there how are you.");
        DictationFormatter.Format("um hello there", "Exact")
            .Should().Be("um hello there");
    }

    [Fact]
    public void VectorNotchWindow_HoverZone_Triggers_On_TopEdge_And_RestingPill()
    {
        // 1920x1080 monitor at (0,0), resting notch 118x32 at scale 1.0 (centerX = 960)
        VectorNotchWindow.IsPointInHoverZone(960, 28, 0, 0, 1920, 118, 32, 1.0, isOpen: false).Should().BeTrue();
        VectorNotchWindow.IsPointInHoverZone(830, 4, 0, 0, 1920, 118, 32, 1.0, isOpen: false).Should().BeTrue();
        VectorNotchWindow.IsPointInHoverZone(830, 60, 0, 0, 1920, 118, 32, 1.0, isOpen: false).Should().BeFalse();

        // When open (640x186), staying inside expanded hysteresis bounds (+52px X, +44px Y) keeps it open
        VectorNotchWindow.IsPointInHoverZone(750, 140, 0, 0, 1920, 640, 186, 1.0, isOpen: true).Should().BeTrue();
        VectorNotchWindow.IsPointInHoverZone(750, 215, 0, 0, 1920, 640, 186, 1.0, isOpen: true).Should().BeTrue();
        VectorNotchWindow.IsPointInHoverZone(750, 260, 0, 0, 1920, 640, 186, 1.0, isOpen: true).Should().BeFalse();
    }

    [Fact]
    public void VectorNotchWindow_ShouldRetractFromHover_Uses_GracePeriod_And_PointerLock()
    {
        long leaveSince = 0;

        // First frame outside starts grace timer, does not retract
        VectorNotchWindow.ShouldRetractFromHover(false, 1000, ref leaveSince, pointerPressed: false).Should().BeFalse();
        leaveSince.Should().Be(1000);

        // Still within 1150ms grace period -> stays open
        VectorNotchWindow.ShouldRetractFromHover(false, 1900, ref leaveSince, pointerPressed: false).Should().BeFalse();

        // Pointer held down -> resets timer and stays open
        VectorNotchWindow.ShouldRetractFromHover(false, 2500, ref leaveSince, pointerPressed: true).Should().BeFalse();
        leaveSince.Should().Be(0);

        // Leave again and pass 1150ms -> retracts
        VectorNotchWindow.ShouldRetractFromHover(false, 3000, ref leaveSince, pointerPressed: false).Should().BeFalse();
        VectorNotchWindow.ShouldRetractFromHover(false, 4200, ref leaveSince, pointerPressed: false).Should().BeTrue();
        leaveSince.Should().Be(0);
    }

    [Fact]
    public void VectorNotchWindow_CursorGaze_Tracks_Cursor_Direction_And_Clamps()
    {
        var (gxRight, gyDown) = VectorNotchWindow.ComputeCursorGaze(1400, 500, 900, 20, 1.0);
        gxRight.Should().BeGreaterThan(0.5);
        gyDown.Should().BeGreaterThan(0.5);
        Math.Sqrt(gxRight * gxRight + gyDown * gyDown).Should().BeLessThanOrEqualTo(1.0001);

        var (gxLeft, gySame) = VectorNotchWindow.ComputeCursorGaze(500, 20, 900, 20, 1.0);
        gxLeft.Should().BeApproximately(-1.0, 0.01);
        gySame.Should().BeApproximately(0.0, 0.01);

        var (gxCenter, gyCenter) = VectorNotchWindow.ComputeCursorGaze(900, 20, 900, 20, 1.0);
        gxCenter.Should().Be(0.0);
        gyCenter.Should().Be(0.0);
    }

    [Fact]
    public void LyricsService_CleansTitles_And_Parses_Synced_Lrc()
    {
        LyricsService.CleanTitle("Blinding Lights (Official Audio) - Remastered 2020")
            .Should().Be("Blinding Lights");

        var (title, artist) = LyricsService.SplitVideoTitle("Daft Punk - Instant Crush (Official Video)", "DaftPunkVEVO");
        title.Should().Be("Instant Crush");
        artist.Should().Be("Daft Punk");

        var lrc = "[offset:500]\n[00:10.50]First line\n[00:15.00]Second line";
        var lines = LyricsService.ParseLrc(lrc);
        lines.Should().HaveCount(2);
        lines[0].StartSec.Should().BeApproximately(10.0, 0.01);
        lines[1].StartSec.Should().BeApproximately(14.5, 0.01);

        LyricsService.ActiveLineIndex(lines, 11.2).Should().Be(0);
        LyricsService.ActiveLineIndex(lines, 15.0).Should().Be(1);
        lines[0].Words.Should().NotBeNull();
        lines[0].Words!.Count.Should().Be(2);
    }

    [Fact]
    public void LyricsService_Parses_EnhancedLrc_Ttml_And_Yrc_WordTimings()
    {
        var enhanced = "[00:01.00]<00:01.00>Hello <00:01.50>world";
        var elrc = LyricsService.ParseLrc(enhanced);
        elrc.Should().HaveCount(1);
        elrc[0].Words.Should().NotBeNull();
        elrc[0].Words!.Count.Should().Be(2);
        elrc[0].Words![0].Text.Should().Be("Hello");
        elrc[0].Words![1].StartSec.Should().BeApproximately(1.5, 0.01);
        LyricsService.WordProgress(elrc[0].Words![0], 1.25).Should().BeApproximately(0.5, 0.01);

        var ttml = "<tt><body><div><p begin=\"00:02.00\" end=\"00:03.20\"><span begin=\"00:02.00\" end=\"00:02.60\">Apple </span><span begin=\"00:02.60\" end=\"00:03.20\">Music</span></p></div></body></tt>";
        var ttmlLines = LyricsService.ParseLrc(ttml);
        ttmlLines.Should().HaveCount(1);
        ttmlLines[0].Words!.Count.Should().Be(2);
        ttmlLines[0].Words![1].Text.Should().Be("Music");

        var yrc = "[5000,1200](5000,400,0)Live (5400,800,0)Lyrics";
        var yrcLines = LyricsService.ParseLrc(yrc);
        yrcLines.Should().HaveCount(1);
        yrcLines[0].StartSec.Should().BeApproximately(5.0, 0.01);
        yrcLines[0].Words!.Count.Should().Be(2);
        yrcLines[0].Words![1].EndSec.Should().BeApproximately(6.2, 0.01);
    }

    [Fact]
    public void ShelfStore_Adds_Deduplicates_And_Clears_Existing_Files()
    {
        var tmpFile = System.IO.Path.GetTempFileName();
        try
        {
            var afterAdd = ShelfStore.AddPath(tmpFile);
            afterAdd.Should().Contain(i => string.Equals(i.Path, tmpFile, StringComparison.OrdinalIgnoreCase));

            var afterDup = ShelfStore.AddPath(tmpFile);
            afterDup.FindAll(i => string.Equals(i.Path, tmpFile, StringComparison.OrdinalIgnoreCase)).Count.Should().Be(1);
        }
        finally
        {
            ShelfStore.Clear();
            try { System.IO.File.Delete(tmpFile); } catch { }
        }
    }

    [Fact]
    public void DictationFormatter_Applies_Dictionary_Snippets_And_Polished_Style()
    {
        var dict = new System.Collections.Generic.Dictionary<string, string>
        {
            ["vox click"] = "VoxClick",
            ["open ai"] = "OpenAI"
        };
        var snippets = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["my email"] = "hello@example.com"
        };

        DictationFormatter.Format("My email.", "Clean", dict, snippets)
            .Should().Be("hello@example.com");

        DictationFormatter.Format("um i dont think vox click is slow", "Polished", dict, snippets)
            .Should().Be("I don't think VoxClick is slow.");
    }

    [Fact]
    public void ClickIndicatorWindow_ComputeArcPoint_Bows_Upward_MidGlide()
    {
        var start = ClickIndicatorWindow.ComputeArcPoint(100, 500, 500, 500, 0.0);
        start.X.Should().Be(100);
        start.Y.Should().Be(500);

        var mid = ClickIndicatorWindow.ComputeArcPoint(100, 500, 500, 500, 0.5);
        mid.X.Should().BeGreaterThan(100);
        mid.Y.Should().BeLessThan(500); // Arc bows upward

        var end = ClickIndicatorWindow.ComputeArcPoint(100, 500, 500, 500, 1.0);
        end.X.Should().Be(500);
        end.Y.Should().Be(500);
    }
}
