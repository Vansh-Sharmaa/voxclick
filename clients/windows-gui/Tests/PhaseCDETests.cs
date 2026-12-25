using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class PhaseCDETests
{
    private sealed class FakeBrowserBackend : IBrowserBackend
    {
        public bool IsConnected { get; set; }
        public bool ConnectResult { get; set; } = true;
        public int ConnectCalls;
        public bool Disposed;
        public List<string> Navigations { get; } = new();
        public List<string> Clicks { get; } = new();
        public List<string> Typed { get; } = new();
        public List<string> Pressed { get; } = new();
        public Func<CancellationToken, Task<BrowserResult>>? NavigateHandler { get; set; }
        public string PageText { get; set; } = "page text";
        public string ScreenshotData { get; set; } = "png-base64";

        public Task<bool> ConnectAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ConnectCalls++;
            IsConnected = ConnectResult;
            return Task.FromResult(ConnectResult);
        }

        public Task<BrowserResult> NavigateAsync(string url, CancellationToken token)
        {
            Navigations.Add(url);
            if (NavigateHandler != null) return NavigateHandler(token);
            return Task.FromResult(BrowserResult.Ok("navigated", new Uri(url).Host));
        }

        public Task<BrowserResult> ClickAsync(string target, CancellationToken token)
        {
            Clicks.Add(target);
            return Task.FromResult(BrowserResult.Ok("clicked"));
        }

        public Task<BrowserResult> TypeAsync(string text, CancellationToken token)
        {
            Typed.Add(text);
            return Task.FromResult(BrowserResult.Ok("typed"));
        }

        public Task<BrowserResult> PressAsync(string key, CancellationToken token)
        {
            Pressed.Add(key);
            return Task.FromResult(BrowserResult.Ok("pressed"));
        }

        public Task<BrowserResult> ReadPageAsync(CancellationToken token) =>
            Task.FromResult(BrowserResult.Ok("read", PageText));

        public Task<BrowserResult> ScreenshotAsync(CancellationToken token) =>
            Task.FromResult(BrowserResult.Ok("screenshot", ScreenshotData));

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public void SpeedFlags_Defaults_Keep_Experimental_Live_Planner_Off()
    {
        var flags = SpeedFlags.Resolve(_ => null);
        flags.BrowserAutomation.Should().BeTrue();
        flags.SpeculativePlanner.Should().BeTrue();
        flags.ParallelScheduler.Should().BeTrue();
        flags.LivePlanner.Should().BeFalse();
    }

    [Fact]
    public void SpeedFlags_Env_Overrides_Settings_And_Parses_Values()
    {
        var env = new Dictionary<string, string?>
        {
            [SpeedFlags.BrowserAutomationEnv] = "off",
            [SpeedFlags.SpeculativePlannerEnv] = "0",
            [SpeedFlags.ParallelSchedulerEnv] = "disabled",
            [SpeedFlags.LivePlannerEnv] = "on",
        };
        var flags = SpeedFlags.Resolve(
            name => env.TryGetValue(name, out var value) ? value : null,
            (key, fallback) => key == "featureBrowserAutomation" ? true : fallback);

        flags.BrowserAutomation.Should().BeFalse();
        flags.SpeculativePlanner.Should().BeFalse();
        flags.ParallelScheduler.Should().BeFalse();
        flags.LivePlanner.Should().BeTrue();

        SpeedFlags.ParseBool("yes", false).Should().BeTrue();
        SpeedFlags.ParseBool("true", false).Should().BeTrue();
        SpeedFlags.ParseBool("no", true).Should().BeFalse();
        SpeedFlags.ParseBool("unknown", true).Should().BeTrue();
        SpeedFlags.ParseBool(null, false).Should().BeFalse();
    }

    [Fact]
    public void SpeedFlags_Reads_Settings_When_Env_Missing()
    {
        var settings = new Dictionary<string, bool>
        {
            ["featureBrowserAutomation"] = false,
            ["featureSpeculativePlanner"] = true,
            ["featureParallelScheduler"] = false,
            ["featureLivePlanner"] = true,
        };
        var flags = SpeedFlags.Resolve(
            _ => null,
            (key, fallback) => settings.TryGetValue(key, out var value) ? value : fallback);

        flags.BrowserAutomation.Should().BeFalse();
        flags.SpeculativePlanner.Should().BeTrue();
        flags.ParallelScheduler.Should().BeFalse();
        flags.LivePlanner.Should().BeTrue();
    }

    [Fact]
    public void BrowserSiteTemplates_Build_Search_And_Play_Urls_From_Table()
    {
        BrowserSiteTemplates.BuildPlayUrl("any singer song")
            .Should().Be("https://www.youtube.com/results?search_query=any%20singer%20song");
        BrowserSiteTemplates.BuildPlayUrl("singer song", "spotify")
            .Should().Be("https://open.spotify.com/search/singer%20song");
        BrowserSiteTemplates.BuildSearchUrl("unknown-site", "cats")
            .Should().Be("https://www.google.com/search?q=cats");
        BrowserSiteTemplates.BuildSearchUrl("maps", "paris")
            .Should().Be("https://www.google.com/maps/search/paris");

        BrowserSiteTemplates.TryFind("yt", out var youtube).Should().BeTrue();
        youtube.Key.Should().Be("youtube");
        BrowserSiteTemplates.TryFind("you tube", out var spaced).Should().BeTrue();
        spaced.Key.Should().Be("youtube");
        BrowserSiteTemplates.DisplayNameForUrl("https://www.youtube.com/watch?v=1")
            .Should().Be("YouTube");
        BrowserSiteTemplates.DisplayNameForUrl("https://example.com/x")
            .Should().Be("example.com");
        BrowserSiteTemplates.DisplayNameForUrl("not a url").Should().Be("browser");
    }

    [Fact]
    public void BrowserUrlPolicy_Rejects_Credentials_And_NonHttp_Urls()
    {
        BrowserUrlPolicy.TryNormalizeHttpUrl("https://example.com/path?q=1", out var valid).Should().BeTrue();
        valid.Should().Be("https://example.com/path?q=1");
        BrowserUrlPolicy.TryNormalizeHttpUrl("javascript:alert(1)", out _).Should().BeFalse();
        BrowserUrlPolicy.TryNormalizeHttpUrl("file:///c:/secret.txt", out _).Should().BeFalse();
        BrowserUrlPolicy.TryNormalizeHttpUrl("example.com", out _).Should().BeFalse();
        BrowserUrlPolicy.TryNormalizeHttpUrl("https://user:pass@example.com/", out _).Should().BeFalse();
        BrowserUrlPolicy.TryNormalizeHttpUrl("", out _).Should().BeFalse();

        BrowserUrlPolicy.IsLoopbackHost("127.0.0.1").Should().BeTrue();
        BrowserUrlPolicy.IsLoopbackHost("localhost").Should().BeTrue();
        BrowserUrlPolicy.IsLoopbackHost("[::1]").Should().BeTrue();
        BrowserUrlPolicy.IsLoopbackHost("example.com").Should().BeFalse();

        BrowserUrlPolicy.IsLoopbackWebSocket("ws://127.0.0.1:9222/devtools/page/1", 9222).Should().BeTrue();
        BrowserUrlPolicy.IsLoopbackWebSocket("ws://localhost:9222/devtools/page/1", 9222).Should().BeTrue();
        BrowserUrlPolicy.IsLoopbackWebSocket("ws://127.0.0.1:9333/devtools/page/1", 9222).Should().BeFalse();
        BrowserUrlPolicy.IsLoopbackWebSocket("ws://example.com:9222/devtools/page/1", 9222).Should().BeFalse();
        BrowserUrlPolicy.IsLoopbackWebSocket("wss://127.0.0.1:9222/x", 9222).Should().BeFalse();
        BrowserUrlPolicy.IsLoopbackWebSocket("not a url", 9222).Should().BeFalse();

        BrowserUrlPolicy.TryDebugPort("9222", out var port).Should().BeTrue();
        port.Should().Be(9222);
        BrowserUrlPolicy.TryDebugPort("0", out _).Should().BeFalse();
        BrowserUrlPolicy.TryDebugPort("70000", out _).Should().BeFalse();
    }

    [Fact]
    public void BrowserKeyMap_Parses_Combos_And_Modifiers()
    {
        BrowserKeyMap.TryParse("enter", out var enter).Should().BeTrue();
        enter.VirtualKey.Should().Be(13);
        enter.Modifiers.Should().Be(0);

        BrowserKeyMap.TryParse("ctrl+a", out var ctrlA).Should().BeTrue();
        ctrlA.Key.Should().Be("a");
        ctrlA.Code.Should().Be("KeyA");
        ctrlA.VirtualKey.Should().Be(65);
        ctrlA.Modifiers.Should().Be(2);

        BrowserKeyMap.TryParse("win+shift+s", out var winShiftS).Should().BeTrue();
        winShiftS.Key.Should().Be("s");
        winShiftS.Code.Should().Be("KeyS");
        winShiftS.VirtualKey.Should().Be(83);
        winShiftS.Modifiers.Should().Be(12);

        BrowserKeyMap.TryParse("f5", out var f5).Should().BeTrue();
        f5.VirtualKey.Should().Be(116);

        BrowserKeyMap.TryParse("bogus+enter", out _).Should().BeFalse();
        BrowserKeyMap.TryParse("", out _).Should().BeFalse();
    }

    [Fact]
    public async Task BrowserAutomation_Delegates_All_Tools_To_Backend()
    {
        var backend = new FakeBrowserBackend();
        using var automation = new BrowserAutomation(backend, enabled: true);

        automation.IsEnabled.Should().BeTrue();

        (await automation.NavigateAsync("https://example.com/a")).Success.Should().BeTrue();
        (await automation.SearchAsync("youtube", "cats & dogs")).Success.Should().BeTrue();
        (await automation.PlayAsync("singer song", "spotify")).Success.Should().BeTrue();
        (await automation.ClickAsync("Play")).Success.Should().BeTrue();
        (await automation.TypeAsync("hello")).Success.Should().BeTrue();
        (await automation.PressAsync("enter")).Success.Should().BeTrue();
        var read = await automation.ReadPageAsync();
        read.Success.Should().BeTrue();
        read.Value.Should().Be("page text");
        var shot = await automation.ScreenshotAsync();
        shot.Success.Should().BeTrue();
        shot.Value.Should().Be("png-base64");

        backend.Navigations.Should().HaveCount(3);
        backend.Navigations[0].Should().Be("https://example.com/a");
        backend.Navigations[1].Should().Contain("youtube.com/results").And.Contain("cats%20%26%20dogs");
        backend.Navigations[2].Should().Be("https://open.spotify.com/search/singer%20song");
        backend.Clicks.Should().Equal("Play");
        backend.Typed.Should().Equal("hello");
        backend.Pressed.Should().Equal("enter");
        backend.IsConnected.Should().BeTrue();
    }

    [Fact]
    public async Task BrowserAutomation_Disabled_Or_Invalid_Url_Does_Not_Connect()
    {
        var backend = new FakeBrowserBackend();
        using var disabled = new BrowserAutomation(backend, enabled: false);
        var disabledResult = await disabled.NavigateAsync("https://example.com");
        disabledResult.Success.Should().BeFalse();
        disabledResult.Message.Should().Contain("disabled");
        backend.ConnectCalls.Should().Be(0);
        (await disabled.WarmAsync()).Should().BeFalse();
        backend.ConnectCalls.Should().Be(0);

        using var enabled = new BrowserAutomation(backend, enabled: true);
        var unsafeResult = await enabled.NavigateAsync("https://user:secret@example.com");
        unsafeResult.Success.Should().BeFalse();
        unsafeResult.Message.Should().Contain("unsafe");
        backend.ConnectCalls.Should().Be(0);
    }

    [Fact]
    public async Task BrowserAutomation_Fails_Fast_On_Backend_Cancel_And_Timeout()
    {
        var backend = new FakeBrowserBackend();
        using var automation = new BrowserAutomation(backend, operationTimeoutMs: 100, enabled: true);

        using var caller = new CancellationTokenSource();
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => automation.NavigateAsync("https://example.com", caller.Token));

        backend.NavigateHandler = async ct =>
        {
            await Task.Delay(5000, ct);
            return BrowserResult.Ok("late");
        };
        var sw = Stopwatch.StartNew();
        var timedOut = await automation.NavigateAsync("https://example.com");
        sw.Stop();
        timedOut.Success.Should().BeFalse();
        timedOut.Message.Should().Contain("timed out");
        sw.ElapsedMilliseconds.Should().BeLessThan(1000);
    }

    [Fact]
    public async Task BrowserAutomation_Connect_Failure_Returns_Failure_And_Dispose_Disposes_Backend()
    {
        var backend = new FakeBrowserBackend { ConnectResult = false };
        var automation = new BrowserAutomation(backend, enabled: true);
        var result = await automation.NavigateAsync("https://example.com");
        result.Success.Should().BeFalse();
        result.Message.Should().Contain("unavailable");
        backend.Navigations.Should().BeEmpty();

        automation.Dispose();
        backend.Disposed.Should().BeTrue();
    }

    [Fact]
    public void CdpClickExpression_Escapes_Selector_As_Json_Literal()
    {
        var expr = CdpBrowserBackend.BuildClickExpression("a[href=\"x\"]");
        expr.Should().Contain("document.querySelector(t)");
        expr.Should().Contain("var t=\"a[href=");
        expr.Should().NotContain("href=\"x\"");
    }

    [Fact]
    public async Task LatencyScenarios_SingleOpen_And_OpenType_Keep_Order()
    {
        var single = await LatencyScenarios.RunAsync(LatencyScenarios.SingleOpen);
        single.Plan.Steps.Should().ContainSingle();
        single.Plan.Steps[0].Action.Should().Be("open");
        single.MaxConcurrency.Should().Be(1);
        single.Events.Select(e => e.Phase).Should().Contain("step_start").And.Contain("step_done");

        var openType = await LatencyScenarios.RunAsync(LatencyScenarios.OpenType);
        openType.Plan.Steps.Should().HaveCount(2);
        openType.Plan.Steps[1].DependsOn.Should().BeEquivalentTo(new[] { "s1" });
        openType.MaxConcurrency.Should().Be(1);
        var phases = openType.Events.Select(e => e.StepId + ":" + e.Phase).ToList();
        phases.Should().ContainInOrder("s1:step_start", "s1:step_done", "s2:step_start", "s2:step_done");
    }

    [Fact]
    public async Task LatencyScenarios_OpenAppSitePlay_Runs_Independent_Opens_In_Parallel()
    {
        var result = await LatencyScenarios.RunAsync(LatencyScenarios.OpenAppSitePlay);
        result.Plan.Steps.Should().HaveCount(3);
        result.Plan.Steps.Should().OnlyContain(s => s.DependsOn.Count == 0);
        result.MaxConcurrency.Should().BeGreaterOrEqualTo(2);
        var events = result.Events.ToList();
        var s1Done = events.FindIndex(e => e.StepId == "s1" && e.Phase == "step_done");
        var s2Start = events.FindIndex(e => e.StepId == "s2" && e.Phase == "step_start");
        var s3Start = events.FindIndex(e => e.StepId == "s3" && e.Phase == "step_start");
        s2Start.Should().BeLessThan(s1Done);
        s3Start.Should().BeLessThan(s1Done);
        events.Should().Contain(e => e.Phase == "browser-navigate");
    }

    [Fact]
    public async Task LatencyScenarios_Parallel_Kill_Switch_Serializes_Steps()
    {
        var result = await LatencyScenarios.RunAsync(LatencyScenarios.OpenAppSitePlay, allowParallel: false);
        result.MaxConcurrency.Should().Be(1);
        var phases = result.Events.Select(e => e.StepId + ":" + e.Phase).ToList();
        phases.Should().ContainInOrder("s1:step_done", "s2:step_start", "s2:step_done", "s3:step_start");
    }

    [Fact]
    public async Task LatencyScenarios_UnknownMultistep_Uses_Model_Fallback_Event()
    {
        var result = await LatencyScenarios.RunAsync(LatencyScenarios.UnknownMultistep);
        result.Plan.Steps.Should().ContainSingle();
        result.Plan.Steps[0].Action.Should().Be("task");
        result.Events.Should().Contain(e => e.Phase == "model-fallback");
        result.Events.Should().Contain(e => e.StepId == "s1" && e.Phase == "step_start");
    }

    [Fact]
    public async Task LatencyScenarios_BrowserFallback_Is_Bounded_And_Counted()
    {
        var result = await LatencyScenarios.RunAsync(LatencyScenarios.BrowserFallback);
        result.FallbackCount.Should().Be(1);
        var phases = result.Events.Select(e => e.Phase).ToList();
        phases.Should().ContainInOrder("browser-attempt", "uia-fallback");
        result.ElapsedMs.Should().BeLessThan(2000);
    }

    [Fact]
    public async Task LatencyScenarios_All_Scenarios_Run_With_Mock_Executor()
    {
        var executed = new List<string>();
        foreach (var scenario in LatencyScenarios.All)
        {
            var result = await LatencyScenarios.RunAsync(scenario, (step, _) =>
            {
                lock (executed) executed.Add(scenario + ":" + step.Id);
                return Task.CompletedTask;
            });
            result.Plan.Steps.Should().NotBeEmpty();
            result.ElapsedMs.Should().BeLessThan(1000);
        }
        executed.Should().Contain("single-open:s1");
        executed.Should().Contain("open-app-site-play:s3");
        executed.Should().Contain("unknown-multistep:s1");
    }

    [Fact]
    public void AppIndex_Rejects_Unsafe_Credential_Url_Without_Launching()
    {
        AppIndex.TryOpenOrFocus("https://user:pass@example.com/", out _, out _).Should().BeFalse();
        AppIndex.TryLaunch("https://user:pass@example.com/", out _).Should().BeFalse();
    }

    [Fact]
    public void AppIndex_Fast_Lookup_Handles_Exact_Compact_Prefix_And_Token()
    {
        var token = Guid.NewGuid().ToString("N").Substring(0, 8);
        var name = $"Qxz{token} Alpha{token}";
        AppIndex.AddEntryForTest(name, "fake.exe");

        AppIndex.FindBestForTest(name, out var exactScore).Should().NotBeNull();
        exactScore.Should().BeGreaterOrEqualTo(100);

        AppIndex.FindBestForTest($"qxz{token}alpha{token}", out var compactScore).Should().NotBeNull();
        compactScore.Should().BeGreaterOrEqualTo(95);

        AppIndex.FindBestForTest($"qxz{token}", out var prefixScore).Should().NotBeNull();
        prefixScore.Should().BeGreaterOrEqualTo(60);

        AppIndex.FindBestForTest($"alpha{token}", out var tokenScore).Should().NotBeNull();
        tokenScore.Should().BeGreaterOrEqualTo(50);

        AppIndex.FindBestForTest("zzzz-no-such-" + token, out var missScore).Should().BeNull();
        missScore.Should().Be(0);
    }

    [Fact]
    public void LivePlannerProtocol_BuildSetupJson_Uses_Model_And_Tool_Declarations()
    {
        using var doc = JsonDocument.Parse(LivePlannerProtocol.BuildSetupJson("custom-live"));
        var setup = doc.RootElement.GetProperty("setup");
        setup.GetProperty("model").GetString().Should().Be("models/custom-live");
        setup.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text")
            .GetString().Should().Contain("action planner");

        var declarations = setup.GetProperty("tools")[0].GetProperty("functionDeclarations");
        var names = declarations.EnumerateArray().Select(d => d.GetProperty("name").GetString()).ToList();
        names.Should().Contain(new[] { "open", "navigate", "search", "play", "click", "type", "press", "task", "done" });

        using var noTools = JsonDocument.Parse(LivePlannerProtocol.BuildSetupJson(null, includeTools: false));
        noTools.RootElement.GetProperty("setup").TryGetProperty("tools", out _).Should().BeFalse();

        LivePlannerProtocol.ResolveModel("").Should().Be(LivePlannerProtocol.DefaultModel);
        LivePlannerProtocol.ResolveModel("gemini-test-live").Should().Be("gemini-test-live");
    }

    [Fact]
    public void LivePlannerProtocol_Parses_ToolCalls_Into_Ordered_Steps()
    {
        var json = """
        {
          "toolCall": {
            "functionCalls": [
              { "name": "search", "args": { "site": "youtube", "query": "singer song" } },
              { "name": "click", "args": { "target": "Play" } }
            ]
          }
        }
        """;
        var batch = LivePlannerProtocol.ParseServerMessage(json, 0);
        batch.HasToolCalls.Should().BeTrue();
        batch.Complete.Should().BeFalse();
        batch.Steps.Should().HaveCount(2);
        batch.Steps[0].Id.Should().Be("s1");
        batch.Steps[0].Action.Should().Be("open");
        batch.Steps[0].Target.Should().Be("https://www.youtube.com/results?search_query=singer%20song");
        batch.Steps[1].Id.Should().Be("s2");
        batch.Steps[1].Action.Should().Be("click");
        batch.Steps[1].Target.Should().Be("Play");
        batch.Steps[1].DependsOn.Should().BeEquivalentTo(new[] { "s1" });
        batch.Steps[1].Source.Should().Be("model");
        batch.Steps[1].AllowModelFallback.Should().BeTrue();
    }

    [Fact]
    public void LivePlannerProtocol_Parses_Play_ArgsJson_And_Previous_Dependencies()
    {
        var previous = new List<PlanStep>
        {
            new() { Id = "s1", Action = "open", Target = "brave" },
        };
        var json = """
        {
          "toolCall": {
            "functionCalls": [
              { "name": "play", "args": "{\"query\":\"hello world\",\"site\":\"spotify\"}" },
              { "name": "type", "args": { "text": "hello" } }
            ]
          }
        }
        """;
        var batch = LivePlannerProtocol.ParseServerMessage(json, 1, previous);
        batch.Steps.Should().HaveCount(2);
        batch.Steps[0].Id.Should().Be("s2");
        batch.Steps[0].Action.Should().Be("open");
        batch.Steps[0].Target.Should().Be("https://open.spotify.com/search/hello%20world");
        batch.Steps[0].DependsOn.Should().BeEmpty();
        batch.Steps[1].Id.Should().Be("s3");
        batch.Steps[1].Action.Should().Be("type");
        batch.Steps[1].Text.Should().Be("hello");
        batch.Steps[1].DependsOn.Should().BeEquivalentTo(new[] { "s1", "s2" });
    }

    [Fact]
    public void LivePlannerProtocol_Parses_TurnComplete_Reply_Setup_And_Errors()
    {
        var complete = LivePlannerProtocol.ParseServerMessage(
            """{"serverContent":{"outputTranscription":{"text":"Opening it"},"turnComplete":true}}""",
            0);
        complete.Complete.Should().BeTrue();
        complete.Reply.Should().Be("Opening it");
        complete.Steps.Should().BeEmpty();

        LivePlannerProtocol.IsSetupComplete("""{"setupComplete":{}}""").Should().BeTrue();
        LivePlannerProtocol.IsSetupComplete("""{"serverContent":{}}""").Should().BeFalse();
        LivePlannerProtocol.IsSetupComplete("not json").Should().BeFalse();
        LivePlannerProtocol.ErrorMessage("""{"error":{"message":"bad setup"}}""").Should().Be("bad setup");
        LivePlannerProtocol.ErrorMessage("""{"setupComplete":{}}""").Should().BeNull();
        LivePlannerProtocol.ParseServerMessage("not json", 0).Steps.Should().BeEmpty();
        LivePlannerProtocol.ParseServerMessage(null, 0).Steps.Should().BeEmpty();
    }

    [Fact]
    public async Task PlannerBenchmark_Selects_Successful_And_Faster_Planner()
    {
        var plan = new ActionPlan
        {
            UtteranceId = "bench",
            Steps = new[] { new PlanStep { Id = "s1", Action = "done" } },
        };
        async Task<ActionPlan?> Live(CancellationToken ct)
        {
            await Task.Delay(2, ct);
            return plan;
        }
        async Task<ActionPlan?> Http(CancellationToken ct)
        {
            await Task.Delay(80, ct);
            return plan;
        }

        var fastLive = await PlannerBenchmark.RunAsync(Live, Http, iterations: 3);
        fastLive.Iterations.Should().Be(3);
        fastLive.LiveSucceeded.Should().BeTrue();
        fastLive.HttpSucceeded.Should().BeTrue();
        fastLive.Preferred.Should().Be("live");
        fastLive.LiveP50Ms.Should().BeLessThan(fastLive.HttpP50Ms);

        var httpOnly = await PlannerBenchmark.RunAsync(
            _ => Task.FromResult<ActionPlan?>(null),
            _ => Task.FromResult<ActionPlan?>(plan),
            iterations: 1);
        httpOnly.LiveSucceeded.Should().BeFalse();
        httpOnly.HttpSucceeded.Should().BeTrue();
        httpOnly.Preferred.Should().Be("http");

        var none = await PlannerBenchmark.RunAsync(
            _ => throw new InvalidOperationException("live down"),
            _ => Task.FromResult<ActionPlan?>(null),
            iterations: 1);
        none.Preferred.Should().Be("none");
    }

    [Fact]
    public void LatencyTrace_MarkCurrent_Records_On_Most_Recent_Trace()
    {
        var trace = LatencyTrace.Begin("cde-trace");
        LatencyTrace.MarkCurrent("intent");
        LatencyTrace.MarkCurrent("dispatch");
        LatencyTrace.MarkCurrent("browser_ready");
        var summary = trace.Summary();
        summary.Should().Contain("intent");
        summary.Should().Contain("dispatch");
        summary.Should().Contain("browser_ready");
        LatencyTrace.Current.Should().BeSameAs(trace);
    }

    [Fact]
    public void LatencyTrace_Child_Forwards_Marks_And_FirstAction_To_Voice_Root()
    {
        var voice = LatencyTrace.Begin("voice-stream");
        voice.Mark("speech_end");
        var plan = LatencyTrace.BeginChild("plan");
        LatencyTrace.MarkCurrent("model");
        LatencyTrace.MarkCurrentFirstAction();
        LatencyTrace.MarkCurrent("step_start");

        LatencyTrace.Current.Should().BeSameAs(plan);
        plan.FirstActionMs.Should().NotBeNull();
        voice.FirstActionMs.Should().NotBeNull();
        plan.Summary().Should().Contain("first-action");
        var root = voice.Summary();
        root.Should().Contain("speech_end");
        root.Should().Contain("model");
        root.Should().Contain("first-action");
        root.Should().Contain("step_start");
    }

    [Fact]
    public void LatencyTrace_Child_Does_Not_Chain_Across_Turns()
    {
        var firstVoice = LatencyTrace.Begin("voice-stream");
        var firstPlan = LatencyTrace.BeginChild("plan");
        LatencyTrace.MarkCurrent("model");

        var secondVoice = LatencyTrace.Begin("voice");
        var secondPlan = LatencyTrace.BeginChild("plan");
        secondPlan.Mark("second-only");

        firstPlan.Summary().Should().Contain("model");
        secondPlan.Summary().Should().Contain("second-only");
        secondVoice.Summary().Should().Contain("second-only");
        firstVoice.Summary().Should().Contain("model");
        firstVoice.Summary().Should().NotContain("second-only");
    }
}
