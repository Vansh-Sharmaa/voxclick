using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class Phase4VoiceCoverageTests
{
    private static RouteDecision Route(string text, bool key = true) =>
        CommandRouter.Route(text, key);

    [Fact]
    public void Every_Catalog_Capability_Example_Routes_Locally_With_Expected_Intent()
    {
        VoiceAppCommands.Capabilities.Should().NotBeEmpty();

        foreach (var capability in VoiceAppCommands.Capabilities)
        {
            capability.Examples.Should().NotBeEmpty();
            foreach (var example in capability.Examples)
            {
                var decision = Route(example);
                decision.Kind.Should().Be(RouteKind.Local, $"'{example}' should be local");
                decision.Intent.Should().Be(capability.Intent, $"'{example}' intent");
            }
        }
    }

    [Fact]
    public void Catalog_Examples_Are_Unique_And_Cover_Major_Categories()
    {
        var examples = VoiceAppCommands.AllExamples.ToList();
        examples.Should().OnlyHaveUniqueItems();

        var categories = VoiceAppCommands.Capabilities.Select(c => c.Category).Distinct().ToList();
        categories.Should().Contain(new[]
        {
            "core", "apps", "input", "media", "window", "browser",
            "editing", "system", "voxclick", "settings", "theme",
            "mode", "approval", "voice",
        });
        VoiceAppCommands.PhraseCount.Should().BeGreaterThan(examples.Count);
    }

    [Fact]
    public void Capability_Descriptions_And_Examples_Are_Non_Empty()
    {
        VoiceAppCommands.Capabilities.Should().OnlyContain(c =>
            !string.IsNullOrWhiteSpace(c.Category) &&
            !string.IsNullOrWhiteSpace(c.Intent) &&
            !string.IsNullOrWhiteSpace(c.Description));
    }

    [Theory]
    [InlineData("open settings", "app_open", "settings")]
    [InlineData("show history", "app_open", "history")]
    [InlineData("go to today", "app_open", "today")]
    [InlineData("switch to app catalog", "app_open", "apps")]
    [InlineData("open command box", "app_open", "commandbox")]
    [InlineData("close settings", "app_close", "settings")]
    [InlineData("close history", "app_close", "history")]
    [InlineData("close today", "app_close", "today")]
    [InlineData("close apps", "app_close", "apps")]
    [InlineData("close command box", "app_close", "commandbox")]
    public void Window_Commands_Map_To_Expected_Intent_And_Target(string input, string intent, string target)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be(intent);
        decision.Target.Should().Be(target);
    }

    [Theory]
    [InlineData("open connection settings", "ConnectionSettings")]
    [InlineData("open model settings", "ModelsSettings")]
    [InlineData("open voice settings", "VoiceSettings")]
    [InlineData("open preferences", "PreferencesSettings")]
    [InlineData("open general settings", "GeneralSettings")]
    [InlineData("open permissions", "PermissionsSettings")]
    [InlineData("open shortcuts", "ShortcutsSettings")]
    [InlineData("open personal commands", "PersonalCommandsSettings")]
    [InlineData("open phone settings", "PhoneSettings")]
    [InlineData("open practice", "PracticeSettings")]
    [InlineData("open safety", "SafetySettings")]
    [InlineData("open privacy", "PrivacySettings")]
    [InlineData("open app notes", "AppNotesSettings")]
    [InlineData("open reminders", "RemindersSettings")]
    [InlineData("open routines", "RoutinesSettings")]
    [InlineData("open skills", "SkillsSettings")]
    [InlineData("open connections", "ConnectionsSettings")]
    [InlineData("open memory", "MemorySettings")]
    [InlineData("open history settings", "HistorySettings")]
    [InlineData("open activity feed", "ActivitySettings")]
    [InlineData("open memory privacy center", "MemoryPrivacySettings")]
    [InlineData("open quality center", "QualitySettings")]
    [InlineData("open advanced settings", "AdvancedSettings")]
    public void Settings_Page_Commands_Map_To_Expected_Tag(string input, string tag)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("app_page");
        decision.Target.Should().Be(tag);
    }

    [Theory]
    [InlineData("dark mode", "dark")]
    [InlineData("switch to light mode", "light")]
    [InlineData("use system theme", "system")]
    [InlineData("toggle theme", "toggle")]
    public void Theme_Commands_Map_To_Expected_Target(string input, string target)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("app_theme");
        decision.Target.Should().Be(target);
    }

    [Theory]
    [InlineData("switch to background mode", "background")]
    [InlineData("drive mode", "drive")]
    [InlineData("guide mode", "guide")]
    [InlineData("dry run mode", "dryrun")]
    [InlineData("next mode", "next")]
    public void Mode_Commands_Map_To_Expected_Target(string input, string target)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("app_mode");
        decision.Target.Should().Be(target);
    }

    [Theory]
    [InlineData("smart approval", "smart")]
    [InlineData("ask every time", "every")]
    [InlineData("auto approve", "never")]
    [InlineData("cycle approval", "next")]
    public void Approval_Commands_Map_To_Expected_Target(string input, string target)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("app_approval");
        decision.Target.Should().Be(target);
    }

    [Theory]
    [InlineData("stop speaking", "stop_speaking")]
    [InlineData("mute voice", "mute_voice")]
    [InlineData("unmute voice", "unmute_voice")]
    [InlineData("toggle voice", "toggle_voice")]
    [InlineData("hands free on", "hands_free_on")]
    [InlineData("disable hands free", "hands_free_off")]
    [InlineData("hot mic on", "hot_mic_on")]
    [InlineData("turn off hot mic", "hot_mic_off")]
    [InlineData("circle select", "circle_select")]
    [InlineData("next guide step", "guide_next")]
    [InlineData("skip guide step", "guide_skip")]
    [InlineData("exit guide", "guide_exit")]
    [InlineData("clear memory", "clear_memory")]
    [InlineData("clear history", "clear_history")]
    public void Voice_Control_Commands_Map_To_Expected_Target(string input, string target)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("app_control");
        decision.Target.Should().Be(target);
    }

    [Theory]
    [InlineData("Please open settings")]
    [InlineData("Hey VoxClick, open settings!")]
    [InlineData("VoxClick, open settings.")]
    [InlineData("OK, please open settings, thanks.")]
    [InlineData("Open Settings")]
    public void Polite_Prefixes_Suffixes_And_Spacing_Are_Normalized(string input)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("app_open");
        decision.Target.Should().Be("settings");
    }

    [Fact]
    public void Normalize_Strips_Repeated_Polite_Fillers()
    {
        VoiceAppCommands.Normalize("  Hey,   VoxClick,  open   Settings, please! ")
            .Should().Be("open settings");
        VoiceAppCommands.Normalize("please open settings please").Should().Be("open settings");
        VoiceAppCommands.Normalize("").Should().BeEmpty();
        VoiceAppCommands.Normalize(null).Should().BeEmpty();
    }

    [Theory]
    [InlineData("go back", "alt+left")]
    [InlineData("go forward", "alt+right")]
    [InlineData("find", "ctrl+f")]
    [InlineData("find on page", "ctrl+f")]
    [InlineData("next tab", "ctrl+tab")]
    [InlineData("previous tab", "ctrl+shift+tab")]
    [InlineData("reopen closed tab", "ctrl+shift+t")]
    [InlineData("zoom in", "ctrl+equals")]
    [InlineData("zoom out", "ctrl+minus")]
    [InlineData("reset zoom", "ctrl+0")]
    [InlineData("undo", "ctrl+z")]
    [InlineData("redo", "ctrl+y")]
    [InlineData("copy", "ctrl+c")]
    [InlineData("cut", "ctrl+x")]
    [InlineData("paste", "ctrl+v")]
    [InlineData("select all", "ctrl+a")]
    [InlineData("save", "ctrl+s")]
    [InlineData("save as", "ctrl+shift+s")]
    [InlineData("print", "ctrl+p")]
    [InlineData("open file", "ctrl+o")]
    [InlineData("lock screen", "win+l")]
    [InlineData("new window", "ctrl+n")]
    [InlineData("new private window", "ctrl+shift+n")]
    [InlineData("home page", "alt+home")]
    [InlineData("show downloads", "ctrl+j")]
    [InlineData("find next", "f3")]
    [InlineData("find previous", "shift+f3")]
    [InlineData("rename file", "f2")]
    [InlineData("paste without formatting", "ctrl+shift+v")]
    [InlineData("next desktop", "win+ctrl+right")]
    [InlineData("previous desktop", "win+ctrl+left")]
    [InlineData("minimize all windows", "win+m")]
    [InlineData("open file explorer", "win+e")]
    [InlineData("open run dialog", "win+r")]
    [InlineData("open windows settings", "win+i")]
    [InlineData("open task manager", "ctrl+shift+esc")]
    [InlineData("take screenshot", "win+shift+s")]
    [InlineData("open clipboard history", "win+v")]
    [InlineData("open emoji", "win+period")]
    [InlineData("quick settings", "win+a")]
    [InlineData("notification center", "win+n")]
    public void New_Browser_Editing_And_System_Shortcuts_Map_To_Expected_Keys(string input, string key)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("press");
        decision.Target.Should().Be(key);
    }

    [Theory]
    [InlineData("read screen")]
    [InlineData("read window text")]
    [InlineData("read my screen")]
    [InlineData("read the screen")]
    [InlineData("read screen text")]
    [InlineData("copy screen text")]
    [InlineData("copy text from screen")]
    [InlineData("copy the screen text")]
    [InlineData("what text is on screen")]
    [InlineData("what text is on my screen")]
    [InlineData("what's written on screen")]
    [InlineData("what is written on screen")]
    public void Read_Screen_Aliases_Stay_Local(string input)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("read_screen");
    }

    [Theory]
    [InlineData("calendar", "https://calendar.google.com")]
    [InlineData("google docs", "https://docs.google.com")]
    [InlineData("google sheets", "https://docs.google.com/spreadsheets")]
    [InlineData("google slides", "https://docs.google.com/presentation")]
    [InlineData("outlook", "https://outlook.live.com")]
    [InlineData("discord", "https://discord.com/app")]
    [InlineData("telegram", "https://web.telegram.org")]
    [InlineData("notion", "https://www.notion.so")]
    [InlineData("figma", "https://www.figma.com")]
    [InlineData("canva", "https://www.canva.com")]
    [InlineData("microsoft teams", "https://teams.microsoft.com")]
    [InlineData("zoom", "https://zoom.us")]
    [InlineData("google meet", "https://meet.google.com")]
    [InlineData("google translate", "https://translate.google.com")]
    [InlineData("google keep", "https://keep.google.com")]
    [InlineData("google photos", "https://photos.google.com")]
    [InlineData("bing", "https://www.bing.com")]
    [InlineData("duckduckgo", "https://duckduckgo.com")]
    [InlineData("threads", "https://www.threads.net")]
    [InlineData("bluesky", "https://bsky.app")]
    [InlineData("trello", "https://trello.com")]
    [InlineData("slack", "https://app.slack.com")]
    [InlineData("dropbox", "https://www.dropbox.com")]
    [InlineData("onedrive", "https://onedrive.live.com")]
    public void Common_Sites_Resolve_To_Expected_Urls(string phrase, string expectedUrl)
    {
        CommandRouter.TryCommonSiteUrl(phrase, out var url).Should().BeTrue();
        url.Should().Be(expectedUrl);
    }

    [Fact]
    public void App_Commands_Do_Not_Hijack_Generic_Routing()
    {
        var open = Route("open notepad");
        open.Intent.Should().Be("open");
        open.Target.Should().Be("notepad");

        var focus = Route("focus settings");
        focus.Intent.Should().Be("focus");
        focus.Target.Should().Be("settings");

        var click = Route("click settings");
        click.Intent.Should().Be("click");
        click.Target.Should().Be("settings");

        var type = Route("type dark mode");
        type.Intent.Should().Be("type");
        type.Target.Should().Be("dark mode");

        var search = Route("search for privacy settings");
        search.Kind.Should().Be(RouteKind.Local);
        search.Intent.Should().Be("open");
        search.Target.Should().Contain("google.com/search");
        search.Target.Should().Contain("privacy");

        var mute = Route("mute");
        mute.Intent.Should().Be("press");
        mute.Target.Should().Be("volume_mute");

        var compound = Route("open privacy settings and click save");
        compound.Kind.Should().Be(RouteKind.Vision);
        compound.Intent.Should().Be("task");

        var genericOpenCompound = Route("open settings and type hello");
        genericOpenCompound.Kind.Should().Be(RouteKind.Vision);
    }

    [Fact]
    public void App_Commands_Stay_Local_Without_A_Vision_Key()
    {
        Route("open settings", key: false).Kind.Should().Be(RouteKind.Local);
        Route("open privacy settings", key: false).Kind.Should().Be(RouteKind.Local);
        Route("dark mode", key: false).Kind.Should().Be(RouteKind.Local);
        Route("organize my downloads folder into subfolders", key: false).Kind.Should().Be(RouteKind.Engine);
    }

    [Fact]
    public void App_Command_Chains_Split_Into_Local_Parts()
    {
        CommandRouter.TrySplitLocal(
                "open settings and switch to dark mode",
                hasGeminiKey: true,
                hasPersonalCommand: null,
                out var decisions)
            .Should().BeTrue();

        decisions.Should().HaveCount(2);
        decisions[0].Intent.Should().Be("app_open");
        decisions[0].Target.Should().Be("settings");
        decisions[1].Intent.Should().Be("app_theme");
        decisions[1].Target.Should().Be("dark");

        CommandRouter.TrySplitLocal(
                "open privacy settings, then light mode and open history",
                hasGeminiKey: true,
                hasPersonalCommand: null,
                out var longer)
            .Should().BeTrue();
        longer.Select(d => d.Intent).Should().Equal("app_page", "app_theme", "app_open");
        longer.Select(d => d.Target).Should().Equal("PrivacySettings", "light", "history");
    }

    [Fact]
    public void App_Commands_Are_Never_Speculative_And_Preserve_Order()
    {
        var appIntents = new[]
        {
            "app_open", "app_close", "app_page", "app_theme",
            "app_mode", "app_approval", "app_control",
        };

        foreach (var intent in appIntents)
        {
            ActionPlanPolicy.CanRunSpeculatively(intent).Should().BeFalse(intent);
            ActionPlanPolicy.IsInteraction(intent).Should().BeTrue(intent);
        }

        ActionPlanPolicy.CanRunSpeculatively("open").Should().BeTrue();
        ActionPlanPolicy.CanRunSpeculatively("navigate").Should().BeTrue();
        ActionPlanPolicy.CanRunSpeculatively("search").Should().BeTrue();

        CommandRouter.TrySplitLocal(
                "open history and open settings",
                hasGeminiKey: true,
                hasPersonalCommand: null,
                out var parts)
            .Should().BeTrue();
        var plan = ActionPlanCompiler.FromDecisions("utterance-1", 0, parts);
        plan.Steps.Should().HaveCount(2);
        plan.Steps[0].Action.Should().Be("app_open");
        plan.Steps[0].Target.Should().Be("history");
        plan.Steps[0].Source.Should().Be("local");
        plan.Steps[1].Action.Should().Be("app_open");
        plan.Steps[1].Target.Should().Be("settings");
        plan.Steps[1].DependsOn.Should().Contain("s1");
    }

    [Fact]
    public void Routing_Benchmark_Over_Catalog_Is_All_Local_And_Fast()
    {
        var result = VoiceRoutingBenchmark.Run(iterations: 3);
        result.Phrases.Should().Be(VoiceAppCommands.AllExamples.Count());
        result.Iterations.Should().Be(3);
        result.LocalRoutes.Should().Be(result.Phrases * 3);
        result.TotalMs.Should().BeGreaterThanOrEqualTo(0);
        result.MeanMs.Should().BeGreaterThanOrEqualTo(0);
        result.P50Ms.Should().BeLessThan(50);
        result.P99Ms.Should().BeLessThan(250);
    }

    [Fact]
    public void Routing_Benchmark_Handles_Empty_Input()
    {
        var result = VoiceRoutingBenchmark.Run(Array.Empty<string>());
        result.Phrases.Should().Be(0);
        result.LocalRoutes.Should().Be(0);
        result.TotalMs.Should().Be(0);
    }

    [Fact]
    public void Route_Stress_Repeated_Catalog_Phrases()
    {
        var examples = VoiceAppCommands.AllExamples.ToList();
        var phrases = Enumerable.Range(0, 100).SelectMany(_ => examples).ToList();

        var stopwatch = Stopwatch.StartNew();
        var local = 0;
        foreach (var phrase in phrases)
        {
            if (CommandRouter.Route(phrase, hasGeminiKey: true).Kind == RouteKind.Local)
                local++;
        }
        stopwatch.Stop();

        local.Should().Be(phrases.Count);
        stopwatch.ElapsedMilliseconds.Should().BeLessThan(15000);
    }

    [Fact]
    public void Route_Stress_Long_Unmatched_Input_Stays_Responsive()
    {
        var input = string.Join(" ", Enumerable.Repeat("something", 1500));
        var stopwatch = Stopwatch.StartNew();
        var decision = CommandRouter.Route(input, hasGeminiKey: true);
        stopwatch.Stop();

        decision.Kind.Should().Be(RouteKind.Vision);
        decision.Intent.Should().Be("task");
        stopwatch.ElapsedMilliseconds.Should().BeLessThan(2000);
    }

    [Fact]
    public void SplitSegments_Stress_Large_Local_Chain()
    {
        var pattern = new[] { "open settings", "dark mode", "scroll down", "mute", "open history", "light mode" };
        var chain = string.Join(" and ", Enumerable.Repeat(pattern, 20).SelectMany(p => p));

        var stopwatch = Stopwatch.StartNew();
        var segments = StreamingCommandExtractor.SplitSegments(
            chain,
            text => CommandRouter.Route(text, hasGeminiKey: true));
        stopwatch.Stop();

        segments.Should().HaveCount(pattern.Length * 20);
        segments.Should().OnlyContain(s => s.Local);
        segments.Take(pattern.Length).Select(s => s.Intent)
            .Should().Equal("app_open", "app_theme", "scroll", "press", "app_open", "app_theme");
        stopwatch.ElapsedMilliseconds.Should().BeLessThan(3000);
    }

    [Fact]
    public void TrySplitLocal_Stress_Large_Local_Chain()
    {
        var chain = string.Join(" and ", Enumerable.Repeat("open settings", 75));
        var stopwatch = Stopwatch.StartNew();
        var ok = CommandRouter.TrySplitLocal(
            chain,
            hasGeminiKey: true,
            hasPersonalCommand: null,
            out var parts);
        stopwatch.Stop();

        ok.Should().BeTrue();
        parts.Should().HaveCount(75);
        parts.Should().OnlyContain(d => d.Kind == RouteKind.Local && d.Intent == "app_open" && d.Target == "settings");
        stopwatch.ElapsedMilliseconds.Should().BeLessThan(3000);
    }
}
