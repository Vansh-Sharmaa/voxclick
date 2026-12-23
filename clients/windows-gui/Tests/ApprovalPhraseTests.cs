using Xunit;

namespace VoxClick.Windows.Tests;

public class ApprovalPhraseTests
{
    [Theory]
    [InlineData("yes")]
    [InlineData("Yes!")]
    [InlineData("go ahead")]
    [InlineData("yes please")]
    [InlineData("please do")]
    [InlineData("haan")]
    [InlineData("do it")]
    public void Accepts_short_yes_answers(string text)
    {
        Assert.True(ConfirmPhrase.TryParse(text, out var accept));
        Assert.True(accept);
    }

    [Theory]
    [InlineData("no")]
    [InlineData("No thanks")]
    [InlineData("cancel")]
    [InlineData("never mind")]
    [InlineData("stop it")]
    [InlineData("nahi")]
    public void Accepts_short_no_answers(string text)
    {
        Assert.True(ConfirmPhrase.TryParse(text, out var accept));
        Assert.False(accept);
    }

    [Theory]
    [InlineData("yes but wait what is this")]
    [InlineData("check my latest email")]
    [InlineData("")]
    public void Rejects_sentences_that_are_not_answers(string text)
    {
        Assert.False(ConfirmPhrase.TryParse(text, out _));
    }
}
