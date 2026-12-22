using FluentAssertions;
using Xunit;

namespace VoxClick.Windows.Tests;

public class DynamicAgentTests
{
    [Fact]
    public void Parse_SplitsReplyAndAction()
    {
        var (reply, cmd) = DynamicAgent.Parse("REPLY: Opening YouTube\nCLICK 420 310");
        reply.Should().Be("Opening YouTube");
        cmd.Should().Be("CLICK 420 310");
    }

    [Fact]
    public void Parse_ReplyOnlyLeavesNoCommand()
    {
        // A lone REPLY line used to fall through as a raw PowerShell command.
        var (reply, cmd) = DynamicAgent.Parse("REPLY: That is the Save button.");
        reply.Should().Be("That is the Save button.");
        cmd.Should().BeEmpty();
    }

    [Fact]
    public void Parse_StripsMarkdownFences()
    {
        var (reply, cmd) = DynamicAgent.Parse("REPLY: Typing\n```\nTYPE hello world\n```");
        reply.Should().Be("Typing");
        cmd.Should().Be("TYPE hello world");
    }

    [Fact]
    public void Parse_KeepsMultiLinePowerShellTogether()
    {
        var (reply, cmd) = DynamicAgent.Parse("REPLY: Listing files\nGet-ChildItem C:\\\nSelect-Object -First 5");
        reply.Should().Be("Listing files");
        cmd.Should().Be("Get-ChildItem C:\\\nSelect-Object -First 5");
    }

    [Theory]
    [InlineData("powershell Get-Date", "Get-Date")]
    [InlineData("powershell.exe -NoProfile -Command Get-Date", "Get-Date")]
    [InlineData("PowerShell: Get-Date", "Get-Date")]
    [InlineData("Get-Date", "Get-Date")]
    public void Parse_StripsPowerShellPrefix(string raw, string expected)
    {
        var (_, cmd) = DynamicAgent.Parse("REPLY: Checking\n" + raw);
        cmd.Should().Be(expected);
    }

    [Fact]
    public void TryParseClick_ReadsBothSeparators()
    {
        DynamicAgent.TryParseClick("CLICK 120 340", out var x, out var y).Should().BeTrue();
        x.Should().Be(120);
        y.Should().Be(340);

        DynamicAgent.TryParseClick("click 12,34", out x, out y).Should().BeTrue();
        x.Should().Be(12);
        y.Should().Be(34);

        DynamicAgent.TryParseClick("CLICK nowhere", out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("Remove-Item -Recurse C:\\Temp\\stuff", true)]
    [InlineData("rm -rf C:\\Temp", true)]
    [InlineData("del C:\\Temp\\a.txt", true)]
    [InlineData("Stop-Process -Name notepad", true)]
    [InlineData("shutdown /s /t 0", true)]
    [InlineData("taskkill /IM chrome.exe /F", true)]
    [InlineData("reg delete HKCU\\Software\\Foo", true)]
    [InlineData("Get-ChildItem C:\\Users", false)]
    [InlineData("Start-Process notepad", false)]
    [InlineData("Set-Clipboard -Value 'hello'", false)]
    public void IsDestructive_FlagsDeletingAndStopping(string command, bool expected)
    {
        DynamicAgent.IsDestructive(command).Should().Be(expected);
    }

    [Theory]
    [InlineData("enter", "{ENTER}")]
    [InlineData("ctrl+t", "^t")]
    [InlineData("alt+tab", "%{TAB}")]
    [InlineData("delete", "{DELETE}")]
    [InlineData("nonsense-key", null)]
    public void SendKeysFor_MapsKnownKeysOnly(string key, string? expected)
    {
        DynamicAgent.SendKeysFor(key).Should().Be(expected);
    }

    [Fact]
    public void EarlyAction_ReturnsOnceActionObjectCloses()
    {
        const string partial =
            "{\"reply\":\"Opening Notepad\",\"transcript\":\"open notepad\",\"action\":{\"type\":\"open\",\"target\":\"notepad\"},";

        var action = DynamicAgent.TryParseEarlyAction(partial);

        action.Should().NotBeNull();
        action!.Type.Should().Be("open");
        action.Target.Should().Be("notepad");
        action.Reply.Should().Be("Opening Notepad");
        action.Transcript.Should().Be("open notepad");
    }

    [Fact]
    public void EarlyAction_WaitsForCompleteActionObject()
    {
        const string partial =
            "{\"reply\":\"Clicking\",\"action\":{\"type\":\"click\",\"element\":3";

        DynamicAgent.TryParseEarlyAction(partial).Should().BeNull();
    }

    [Fact]
    public void EarlyAction_HandlesNestedBracesInsideStrings()
    {
        const string partial =
            "{\"reply\":\"Typing\",\"transcript\":\"type {hello}\",\"action\":{\"type\":\"type\",\"text\":\"a {b} c\"}";

        var action = DynamicAgent.TryParseEarlyAction(partial);

        action.Should().NotBeNull();
        action!.Type.Should().Be("type");
        action.Text.Should().Be("a {b} c");
        action.Transcript.Should().Be("type {hello}");
    }

    [Theory]
    [InlineData("win+up", 0x26, false, false, false, true)]
    [InlineData("ctrl+win+left", 0x25, true, false, false, true)]
    [InlineData("windows+d", 0x44, false, false, false, true)]
    [InlineData("media_play_pause", 0xB3, false, false, false, false)]
    [InlineData("media_next", 0xB0, false, false, false, false)]
    [InlineData("media_prev", 0xB1, false, false, false, false)]
    [InlineData("volume_mute", 0xAD, false, false, false, false)]
    [InlineData("volume_up", 0xAF, false, false, false, false)]
    [InlineData("volume_down", 0xAE, false, false, false, false)]
    public void ParseKeyCombo_SupportsWinAndMediaKeys(
        string combo, int expectedVk, bool expectedCtrl, bool expectedAlt, bool expectedShift, bool expectedWin)
    {
        DynamicAgent.TryParseKeyCombo(combo, out var vk, out var ctrl, out var alt, out var shift, out var win)
            .Should().BeTrue();
        vk.Should().Be((ushort)expectedVk);
        ctrl.Should().Be(expectedCtrl);
        alt.Should().Be(expectedAlt);
        shift.Should().Be(expectedShift);
        win.Should().Be(expectedWin);
    }

    [Theory]
    [InlineData("hyper+a")]
    [InlineData("win+notakey")]
    [InlineData("")]
    public void ParseKeyCombo_RejectsUnknownModifiersOrKeys(string combo)
    {
        DynamicAgent.TryParseKeyCombo(combo, out _, out _, out _, out _, out _).Should().BeFalse();
    }
}
