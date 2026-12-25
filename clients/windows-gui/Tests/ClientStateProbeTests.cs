using FluentAssertions;
using Xunit;

namespace VoxClick.Windows.Tests;

public class ClientStateProbeTests
{
    [Fact]
    public void Window_title_is_redacted_and_collapsed()
    {
        ClientStateProbe.SanitizeWindowTitle(null).Should().BeNull();
        ClientStateProbe.SanitizeWindowTitle("   ").Should().BeNull();
        ClientStateProbe.SanitizeWindowTitle("  Inbox \n -  Chrome  ").Should().Be("Inbox - Chrome");
        ClientStateProbe.SanitizeWindowTitle("token=supersecretvalue password: hunter2").Should().NotContain("supersecretvalue").And.NotContain("hunter2");
        ClientStateProbe.SanitizeWindowTitle("Account 1234 5678 9012 3456").Should().Contain("[redacted]");
    }

    [Fact]
    public void Window_title_is_capped()
    {
        var longTitle = new string('a', ClientStateProbe.MaxWindowTitleChars + 50);
        ClientStateProbe.SanitizeWindowTitle(longTitle)!.Length.Should().Be(ClientStateProbe.MaxWindowTitleChars);
    }

    [Fact]
    public void Snapshot_change_detects_a_tab_title_change()
    {
        var first = new ClientStateSnapshot(new[] { "ctrl" }, "Chrome", "Inbox - Chrome", 10, 20, "", true);
        var same = new ClientStateSnapshot(new[] { "ctrl" }, "Chrome", "Inbox - Chrome", 10, 20, "", true);
        var differentTab = new ClientStateSnapshot(new[] { "ctrl" }, "Chrome", "Sent - Chrome", 10, 20, "", true);
        first.SameAs(same).Should().BeTrue();
        first.SameAs(differentTab).Should().BeFalse();
    }
}
