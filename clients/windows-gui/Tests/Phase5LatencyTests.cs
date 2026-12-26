using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class Phase5LatencyTests
{
    private static string FakeProfileFolder(Environment.SpecialFolder folder) => folder switch
    {
        Environment.SpecialFolder.DesktopDirectory => @"C:\Users\me\Desktop",
        Environment.SpecialFolder.MyDocuments => @"C:\Users\me\Documents",
        Environment.SpecialFolder.MyPictures => @"C:\Users\me\Pictures",
        Environment.SpecialFolder.MyMusic => @"C:\Users\me\Music",
        Environment.SpecialFolder.MyVideos => @"C:\Users\me\Videos",
        Environment.SpecialFolder.UserProfile => @"C:\Users\me",
        _ => string.Empty,
    };

    [Theory]
    [InlineData("desktop", @"C:\Users\me\Desktop", "Desktop")]
    [InlineData("the desktop folder", @"C:\Users\me\Desktop", "Desktop")]
    [InlineData("documents", @"C:\Users\me\Documents", "Documents")]
    [InlineData("my documents folder", @"C:\Users\me\Documents", "Documents")]
    [InlineData("docs", @"C:\Users\me\Documents", "Documents")]
    [InlineData("downloads", @"C:\Users\me\Downloads", "Downloads")]
    [InlineData("my downloads folder", @"C:\Users\me\Downloads", "Downloads")]
    [InlineData("photos", @"C:\Users\me\Pictures", "Pictures")]
    [InlineData("my pictures", @"C:\Users\me\Pictures", "Pictures")]
    [InlineData("music", @"C:\Users\me\Music", "Music")]
    [InlineData("videos", @"C:\Users\me\Videos", "Videos")]
    [InlineData("home", @"C:\Users\me", "Home")]
    [InlineData("recycle bin", "shell:RecycleBinFolder", "Recycle Bin")]
    [InlineData("this pc", "shell:MyComputerFolder", "This PC")]
    public void KnownFolders_Resolve_Spoken_Names_Deterministically(string query, string target, string display)
    {
        KnownFolders.TryResolve(query, out var resolved, out var name, FakeProfileFolder).Should().BeTrue();
        resolved.Should().Be(target);
        name.Should().Be(display);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("notepad")]
    [InlineData("downloads and folders")]
    public void KnownFolders_Reject_Non_Folder_Or_Compound_Text(string query)
    {
        KnownFolders.TryResolve(query, out _, out _, FakeProfileFolder).Should().BeFalse();
    }

    [Fact]
    public void KnownFolders_Uses_Real_Profile_When_No_Provider_Is_Given()
    {
        KnownFolders.TryResolve("downloads", out var downloads, out var name).Should().BeTrue();
        name.Should().Be("Downloads");
        downloads.Should().Be(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
    }

    [Fact]
    public void Known_Folder_Open_Is_A_Local_Route_Without_A_Model()
    {
        foreach (var phrase in new[] { "open downloads", "open the downloads folder", "launch documents folder" })
        {
            var decision = CommandRouter.Route(phrase, hasGeminiKey: false);
            decision.Kind.Should().Be(RouteKind.Local, phrase);
            decision.Intent.Should().Be("open", phrase);
        }
    }

    [Fact]
    public void AppIndex_HasMatch_Recognizes_Known_Folders_Without_Side_Effects()
    {
        AppIndex.HasMatch("downloads folder", out var downloads).Should().BeTrue();
        downloads.Should().Be("Downloads");
        AppIndex.HasMatch("Recycle Bin", out var bin).Should().BeTrue();
        bin.Should().Be("Recycle Bin");
        AppIndex.HasMatch("zzzz-not-a-folder-" + Guid.NewGuid().ToString("N"), out _).Should().BeFalse();
    }

    [Fact]
    public async Task LatencyTrace_Stages_Expose_Ordered_Timings_Summing_To_Marked_Time()
    {
        var trace = LatencyTrace.Begin("phase5-stages");
        trace.Mark("window+fp");
        await Task.Delay(5);
        trace.Mark("spec-hit");
        await Task.Delay(5);
        trace.Mark("frame-reuse");
        trace.Mark("uia-reuse");
        await Task.Delay(5);
        trace.Mark("model");

        var stages = trace.Stages;
        stages.Select(s => s.Stage).Should().Equal("window+fp", "spec-hit", "frame-reuse", "uia-reuse", "model");
        stages.Should().OnlyContain(s => s.Ms >= 0);
        stages.Where(s => s.Stage is "spec-hit" or "model").Should().OnlyContain(s => s.Ms > 0);
        trace.MarkedMs.Should().BeApproximately(stages.Sum(s => s.Ms), 0.001);
        trace.MarkedMs.Should().BeLessOrEqualTo(trace.TotalMs + 1);
        trace.Summary().Should().Contain("spec-hit").And.Contain("model");
    }

    [Fact]
    public void LatencyBenchmarks_Budgets_Cover_Every_Scenario()
    {
        foreach (var scenario in LatencyScenarios.All)
        {
            LatencyBenchmarks.Budgets.Should().ContainKey(scenario);
            var budget = LatencyBenchmarks.Budgets[scenario];
            budget.P50Ms.Should().BeGreaterThan(0);
            budget.P95Ms.Should().BeGreaterOrEqualTo(budget.P50Ms);
        }
    }

    [Fact]
    public async Task LatencyBenchmarks_Meet_Budgets_And_Report_Percentiles()
    {
        var report = await LatencyBenchmarks.RunAsync(iterations: 3);

        report.Scenarios.Should().HaveCount(LatencyScenarios.All.Length);
        report.MeetsBudget.Should().BeTrue(report.Format());
        foreach (var stats in report.Scenarios)
        {
            stats.Runs.Should().Be(3);
            stats.MinMs.Should().BeLessOrEqualTo(stats.P50Ms);
            stats.P50Ms.Should().BeLessOrEqualTo(stats.P95Ms);
            stats.P95Ms.Should().BeLessOrEqualTo(stats.MaxMs);
            stats.MaxConcurrency.Should().BeGreaterOrEqualTo(1);
        }
        var fallback = report.Scenarios.Single(s => s.Scenario == LatencyScenarios.BrowserFallback);
        fallback.Fallbacks.Should().Be(1);
        var parallel = report.Scenarios.Single(s => s.Scenario == LatencyScenarios.OpenAppSitePlay);
        parallel.MaxConcurrency.Should().BeGreaterOrEqualTo(2);

        var text = report.Format();
        text.Should().Contain("meets budget: yes");
        foreach (var scenario in LatencyScenarios.All) text.Should().Contain(scenario);
    }
}
