using System.Threading.Tasks;
using FluentAssertions;
using Xunit;

namespace Freefall.Windows.Tests;

public class KeyProbeTests
{
    [Fact]
    public async Task Unknown_key_is_saved_without_a_test()
    {
        var result = await KeyProbe.TestAsync("SOME_UNLISTED_KEY", "x");
        result.Save.Should().BeTrue();
        result.Message.Should().Contain("no test");
    }

    [Fact]
    public async Task Provider_without_an_endpoint_is_saved_without_a_test()
    {
        // deepgram is in providers.json with a key env but no base URL.
        var result = await KeyProbe.TestAsync("DEEPGRAM_API_KEY", "x");
        result.Save.Should().BeTrue();
        result.Message.Should().Contain("no endpoint");
    }
}
