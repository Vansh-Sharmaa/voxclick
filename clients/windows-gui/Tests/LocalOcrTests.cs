using FluentAssertions;
using Xunit;
using Freefall.Windows;

namespace Freefall.Windows.Tests;

public class LocalOcrTests
{
    [Fact]
    public void Score_ExactAndBoundaryMatchesAreHighConfidence()
    {
        LocalOcr.Score("Save", "Save").Should().Be(1.0);
        LocalOcr.Score("Save", "save file").Should().Be(0.94);
        LocalOcr.Score("File", "Save file").Should().Be(0.94);
        LocalOcr.Score("Save", "Click Save now").Should().Be(0.88);
    }

    [Fact]
    public void Score_ToleratesSmallTyposAboveThreshold()
    {
        var typo = LocalOcr.Score("settings", "setings");
        typo.Should().BeGreaterOrEqualTo(LocalOcr.ClickConfidence);

        LocalOcr.Score("click", "clik").Should().BeGreaterOrEqualTo(LocalOcr.ClickConfidence);
    }

    [Fact]
    public void Score_RejectsUnrelatedOrPartialMultiWordLabels()
    {
        LocalOcr.Score("Save", "Submit").Should().Be(0);
        LocalOcr.Score("", "Save").Should().Be(0);
        LocalOcr.Score("Save", "").Should().Be(0);

        // Only one of two words present is below the 0.78 click threshold.
        LocalOcr.Score("save as", "save file").Should().Be(0);
    }

    [Fact]
    public void Score_MatchesMultiWordLabelsWhenAllTokensAppear()
    {
        var score = LocalOcr.Score("save as", "Save As");
        score.Should().Be(1.0);

        var reordered = LocalOcr.Score("save file", "save the file");
        reordered.Should().BeGreaterOrEqualTo(LocalOcr.ClickConfidence);
    }

    [Fact]
    public void Score_NormalizesCaseAndPunctuation()
    {
        LocalOcr.Score("Save...", "  SAVE  ").Should().Be(1.0);
    }
}
