using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace Freefall.Windows.Tests;

public class BrainControlTests
{
    [Fact]
    public void PortOf_reads_the_url_and_falls_back_to_the_catalog()
    {
        BrainControl.PortOf("ws://127.0.0.1:9123/v1/session").Should().Be(9123);
        BrainControl.PortOf("127.0.0.1:9123").Should().Be(9123);
        BrainControl.PortOf("").Should().Be(ProviderCatalog.BrainPort);
        BrainControl.PortOf(null).Should().Be(ProviderCatalog.BrainPort);
    }

    [Fact]
    public void ControlFile_is_in_the_brain_data_folder_per_port()
    {
        var path = BrainControl.ControlFilePath(8765);
        path.Should().EndWith(@"\.freefall\control-8765.json");
    }

    [Fact]
    public void BuildRequest_carries_the_token_the_op_and_its_arguments()
    {
        var line = BrainControl.BuildRequest("secret", "today", new { id = 7 }).TrimEnd('\n');
        using var doc = JsonDocument.Parse(line);
        doc.RootElement.GetProperty("token").GetString().Should().Be("secret");
        doc.RootElement.GetProperty("op").GetString().Should().Be("today");
        doc.RootElement.GetProperty("id").GetInt32().Should().Be(7);
    }

    [Fact]
    public void BuildRequest_without_arguments_is_token_and_op_only()
    {
        using var doc = JsonDocument.Parse(BrainControl.BuildRequest("t", "quality"));
        doc.RootElement.EnumerateObject().Should().HaveCount(2);
    }
}
