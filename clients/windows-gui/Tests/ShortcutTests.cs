using System;
using Xunit;
using FluentAssertions;
using Freefall.Windows;
using Windows.System;

namespace Freefall.Windows.Tests;

public class ShortcutKeysTests
{
    [Theory]
    [InlineData(VirtualKey.A, "A")]
    [InlineData(VirtualKey.Z, "Z")]
    [InlineData(VirtualKey.Number0, "0")]
    [InlineData(VirtualKey.Number9, "9")]
    [InlineData(VirtualKey.F1, "F1")]
    [InlineData(VirtualKey.F12, "F12")]
    [InlineData(VirtualKey.F24, "F24")]
    [InlineData(VirtualKey.Space, "Space")]
    [InlineData(VirtualKey.Enter, "Enter")]
    [InlineData(VirtualKey.Escape, "Escape")]
    [InlineData(VirtualKey.Tab, "Tab")]
    [InlineData(VirtualKey.Back, "Backspace")]
    [InlineData(VirtualKey.Delete, "Delete")]
    public void KeyName_MapsSupportedKeys(VirtualKey key, string expected)
    {
        ShortcutKeys.KeyName(key).Should().Be(expected);
    }

    [Fact]
    public void KeyName_ReturnsEmpty_ForUnsupportedKeys()
    {
        ShortcutKeys.KeyName(VirtualKey.Up).Should().BeEmpty();
        ShortcutKeys.KeyName(VirtualKey.Control).Should().BeEmpty();
    }

    [Fact]
    public void FromKey_RequiresModifierAndSupportedKey()
    {
        ShortcutKeys.FromKey(VirtualKey.Space, ctrl: false, alt: false, shift: false, win: false).Should().BeNull();
        ShortcutKeys.FromKey(VirtualKey.Up, ctrl: true, alt: false, shift: false, win: false).Should().BeNull();
    }

    [Fact]
    public void FromKey_BuildsDisplayableShortcut()
    {
        var shortcut = ShortcutKeys.FromKey(VirtualKey.Space, ctrl: true, alt: false, shift: true, win: false);

        shortcut.Should().NotBeNull();
        shortcut!.Key.Should().Be("Space");
        shortcut.Modifiers.Should().Be("Ctrl+Shift");
        shortcut.Display.Should().Be("Ctrl+Shift+Space");
    }

    [Fact]
    public void Same_IgnoresModifierOrderAndAliases()
    {
        var a = new Shortcut { Key = "Space", Modifiers = "Ctrl+Shift" };
        var b = new Shortcut { Key = "space", Modifiers = "Shift+Control" };
        var c = new Shortcut { Key = "Space", Modifiers = "Ctrl" };

        ShortcutKeys.Same(a, b).Should().BeTrue();
        ShortcutKeys.Same(a, c).Should().BeFalse();
        ShortcutKeys.Same(a, null).Should().BeFalse();
    }
}

public class CompanionSettingsTests
{
    [Fact]
    public void Defaults_MatchOnboardingLabels()
    {
        var companion = new CompanionSettings();

        companion.Talk.Display.Should().Be("Ctrl+Space");
        companion.Open!.Display.Should().Be("Ctrl+Shift+Space");
        companion.Stop.Should().BeNull();
    }

    [Fact]
    public void Clone_IsDetached()
    {
        var original = new CompanionSettings();
        var clone = original.Clone();

        clone.Talk = new Shortcut { Key = "T", Modifiers = "Ctrl+Alt" };
        clone.Stop = new Shortcut { Key = "Escape", Modifiers = "Ctrl" };

        original.Talk.Display.Should().Be("Ctrl+Space");
        original.Stop.Should().BeNull();
        clone.Talk.Display.Should().Be("Ctrl+Alt+T");
        clone.Stop!.Display.Should().Be("Ctrl+Escape");
    }
}
