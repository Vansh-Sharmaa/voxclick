using FluentAssertions;
using Xunit;

namespace VoxClick.Windows.Tests;

public class UiaMatchTests
{
    [Theory]
    [InlineData("the Save button", "Save")]
    [InlineData("Save button", "Save")]
    [InlineData("Close", "Close")]
    [InlineData("  the  \"Send\" link ", "Send")]
    [InlineData("checkbox", "checkbox")] // no leading space, so never strip the whole label
    [InlineData("File menu", "File")]
    [InlineData("Settings tab", "Settings")]
    [InlineData("", "")]
    public void NormalizeLabel_StripsArticlesAndControlNouns(string raw, string expected)
    {
        UiaMatch.NormalizeLabel(raw).Should().Be(expected);
    }

    [Theory]
    [InlineData(50000, true)]  // Button
    [InlineData(50005, true)]  // Hyperlink
    [InlineData(50011, true)]  // MenuItem
    [InlineData(50019, true)]  // TabItem
    [InlineData(50003, true)]  // ComboBox
    [InlineData(50020, false)] // Text
    [InlineData(50032, false)] // Window
    public void IsClickable_AcceptsInteractiveControlTypesOnly(int controlType, bool expected)
    {
        UiaMatch.IsClickable(controlType).Should().Be(expected);
    }

    [Fact]
    public void Score_PrefersExactClickableMatch()
    {
        var exactButton = UiaMatch.Score("Save", "Save", 50000, offscreen: false);
        var prefixText = UiaMatch.Score("Save all", "Save", 50020, offscreen: false);
        var exactText = UiaMatch.Score("Save", "Save", 50020, offscreen: false);
        var offscreenButton = UiaMatch.Score("Save", "Save", 50000, offscreen: true);
        var unrelated = UiaMatch.Score("Cancel", "Save", 50000, offscreen: false);

        exactButton.Should().BeGreaterThan(prefixText);
        exactButton.Should().BeGreaterThan(exactText);
        offscreenButton.Should().Be(0);
        unrelated.Should().Be(0);
    }

    [Fact]
    public void Score_IsCaseInsensitiveAndHandlesEllipsis()
    {
        UiaMatch.Score("SAVE", "save", 50000, false).Should().BeGreaterThan(0);
        UiaMatch.Score("Save...", "Save", 50000, false).Should().BeGreaterThan(0);
        UiaMatch.Score("Save…", "Save", 50000, false).Should().BeGreaterThan(0);
    }

    [Fact]
    public void NameVariants_IncludesCapitalizedAndEllipsisSpellings()
    {
        var variants = UiaMatch.NameVariants("the save button");
        variants.Should().Contain("save");
        variants.Should().Contain("Save");
        variants.Should().Contain("Save...");
        variants.Should().Contain("Save…");
        UiaMatch.NameVariants("").Should().BeEmpty();
    }

    [Theory]
    [InlineData("the Notepad window", "Notepad")]
    [InlineData("Notepad", "Notepad")]
    [InlineData("Settings app", "Settings")]
    public void NormalizeWindowLabel_StripsArticleAndSuffix(string raw, string expected)
    {
        UiaMatch.NormalizeWindowLabel(raw).Should().Be(expected);
    }

    [Fact]
    public void WindowScore_RanksExactOverContains()
    {
        var exact = UiaMatch.WindowScore("Notepad", "Notepad");
        var prefix = UiaMatch.WindowScore("Notepad - notes.txt", "Notepad");
        var contains = UiaMatch.WindowScore("My Notepad backup", "Notepad");
        var none = UiaMatch.WindowScore("Calculator", "Notepad");

        exact.Should().BeGreaterThan(prefix);
        prefix.Should().BeGreaterThan(contains);
        contains.Should().BeGreaterThan(0);
        none.Should().Be(0);
    }
}
