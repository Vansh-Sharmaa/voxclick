using FluentAssertions;
using Xunit;

namespace Freefall.Windows.Tests;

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
}
