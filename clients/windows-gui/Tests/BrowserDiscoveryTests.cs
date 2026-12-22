using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class BrowserDiscoveryTests
{
    private sealed class StubBrowserBackend : IBrowserBackend
    {
        public bool ConnectResult { get; set; } = true;
        public Func<CancellationToken, Task<BrowserResult>>? NavigateHandler { get; set; }
        public bool IsConnected { get; set; }

        public Task<bool> ConnectAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            IsConnected = ConnectResult;
            return Task.FromResult(ConnectResult);
        }

        public Task<BrowserResult> NavigateAsync(string url, CancellationToken token) =>
            NavigateHandler != null
                ? NavigateHandler(token)
                : Task.FromResult(BrowserResult.Ok("navigated", new Uri(url).Host));

        public Task<BrowserResult> ClickAsync(string target, CancellationToken token) => Task.FromResult(BrowserResult.Ok());
        public Task<BrowserResult> TypeAsync(string text, CancellationToken token) => Task.FromResult(BrowserResult.Ok());
        public Task<BrowserResult> PressAsync(string key, CancellationToken token) => Task.FromResult(BrowserResult.Ok());
        public Task<BrowserResult> ReadPageAsync(CancellationToken token) => Task.FromResult(BrowserResult.Ok());
        public Task<BrowserResult> ScreenshotAsync(CancellationToken token) => Task.FromResult(BrowserResult.Ok());
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void ParseExecutableFromCommand_HandlesQuotedUnquotedAndEnvExpandedPaths()
    {
        var quoted = BrowserDiscovery.ParseExecutableFromCommand(
            "\"C:\\Program Files\\Example Browser\\browser.exe\" --single-argument %1");
        quoted.Should().Be(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) is var _ ? quoted : null);
        quoted.Should().EndWith("browser.exe");
        quoted.Should().Contain("Example Browser");

        var unquoted = BrowserDiscovery.ParseExecutableFromCommand(
            @"C:\Program Files\Example Browser\browser.exe --single-argument %1");
        unquoted.Should().Be(quoted);

        var expanded = BrowserDiscovery.ParseExecutableFromCommand(@"%SystemRoot%\System32\notepad.exe");
        expanded.Should().NotBeNull();
        expanded.Should().EndWith("notepad.exe");
        expanded.Should().NotContain("%SystemRoot%");

        BrowserDiscovery.ParseExecutableFromCommand("").Should().BeNull();
        BrowserDiscovery.ParseExecutableFromCommand("   ").Should().BeNull();
        BrowserDiscovery.ParseExecutableFromCommand("\"").Should().BeNull();
    }

    [Fact]
    public void SelectTarget_PrefersOpenedBrowser_ThenDefaultBrowser()
    {
        var foreground = @"C:\Browsers\Foreground\browser.exe";
        var remembered = @"C:\Browsers\Remembered\browser.exe";
        var running = @"C:\Browsers\Running\browser.exe";
        var defaultExe = @"C:\Browsers\Default\browser.exe";
        var registered = new[] { foreground, remembered, running, defaultExe };

        var withForeground = BrowserDiscovery.SelectTarget(new BrowserSelectionInput(
            null, foreground, remembered, new[] { running }, new[] { foreground, remembered, running }, defaultExe, registered));
        withForeground.Should().NotBeNull();
        withForeground!.ExecutablePath.Should().Be(foreground);
        withForeground.Source.Should().Be(BrowserSelectionSource.Foreground);

        var openedRemembered = BrowserDiscovery.SelectTarget(new BrowserSelectionInput(
            null, null, remembered, new[] { running }, new[] { remembered, running }, defaultExe, registered));
        openedRemembered.Should().NotBeNull();
        openedRemembered!.ExecutablePath.Should().Be(remembered);
        openedRemembered.Source.Should().Be(BrowserSelectionSource.UserOpened);
        openedRemembered.IsRunning.Should().BeTrue();

        var noOpened = BrowserDiscovery.SelectTarget(new BrowserSelectionInput(
            null, null, "", Array.Empty<string>(), Array.Empty<string>(), defaultExe, registered));
        noOpened.Should().NotBeNull();
        noOpened!.ExecutablePath.Should().Be(defaultExe);
        noOpened.Source.Should().Be(BrowserSelectionSource.Default);
        noOpened.IsRunning.Should().BeFalse();

        var noBrowser = BrowserDiscovery.SelectTarget(new BrowserSelectionInput(
            null, null, "", Array.Empty<string>(), Array.Empty<string>(), null, registered));
        noBrowser.Should().BeNull();
    }

    [Fact]
    public async Task BrowserNavigator_Timeout_NeverTriggersSecondBrowserOpen()
    {
        var backend = new StubBrowserBackend
        {
            NavigateHandler = async ct =>
            {
                await Task.Delay(5000, ct);
                return BrowserResult.Ok("late");
            },
        };
        using var automation = new BrowserAutomation(backend, operationTimeoutMs: 80, enabled: true);
        var directCalls = 0;
        var navigator = new BrowserNavigator(automation, automationEnabled: true, (_, _) =>
        {
            directCalls++;
            return BrowserResult.Ok("opened");
        });

        var sw = Stopwatch.StartNew();
        var result = await navigator.NavigateAsync("https://example.com");
        sw.Stop();

        result.Success.Should().BeFalse();
        result.FailureKind.Should().Be(BrowserFailureKind.Timeout);
        result.Message.Should().Contain("timed out");
        directCalls.Should().Be(0);
        sw.ElapsedMilliseconds.Should().BeLessThan(1000);
    }

    [Fact]
    public async Task BrowserNavigator_Unavailable_OpensDirectlyExactlyOnce()
    {
        var backend = new StubBrowserBackend { ConnectResult = false };
        using var automation = new BrowserAutomation(backend, enabled: true);
        var urls = new List<string>();
        var navigator = new BrowserNavigator(automation, automationEnabled: true, (url, _) =>
        {
            urls.Add(url);
            return BrowserResult.Ok("opened");
        });

        var result = await navigator.NavigateAsync("https://example.com/path");

        result.Success.Should().BeTrue();
        urls.Should().Equal("https://example.com/path");
    }

    [Fact]
    public async Task BrowserNavigator_DisabledAutomation_OpensDirectlyOnce()
    {
        var backend = new StubBrowserBackend();
        using var automation = new BrowserAutomation(backend, enabled: false);
        var directCalls = 0;
        var navigator = new BrowserNavigator(automation, automationEnabled: false, (_, _) =>
        {
            directCalls++;
            return BrowserResult.Ok("opened");
        });

        var result = await navigator.NavigateAsync("https://example.com");

        result.Success.Should().BeTrue();
        directCalls.Should().Be(1);
    }

    [Fact]
    public void BrowserNavigationPolicy_OnlyAllowsDirectOpenWhenNoBrowserWasTouched()
    {
        BrowserNavigationPolicy.AllowsDirectOpen(BrowserResult.Fail("timed out", BrowserFailureKind.Timeout)).Should().BeFalse();
        BrowserNavigationPolicy.AllowsDirectOpen(BrowserResult.Fail("failed", BrowserFailureKind.Failed)).Should().BeFalse();
        BrowserNavigationPolicy.AllowsDirectOpen(BrowserResult.Fail("invalid", BrowserFailureKind.InvalidUrl)).Should().BeFalse();
        BrowserNavigationPolicy.AllowsDirectOpen(BrowserResult.Fail("unavailable", BrowserFailureKind.Unavailable)).Should().BeTrue();
        BrowserNavigationPolicy.AllowsDirectOpen(BrowserResult.Fail("disabled", BrowserFailureKind.Disabled)).Should().BeTrue();
        BrowserNavigationPolicy.AllowsDirectOpen(BrowserResult.Ok()).Should().BeFalse();
    }

    [Fact]
    public void OpenUrl_RejectsUnsafeUrlsWithoutLaunching()
    {
        var result = BrowserDiscovery.OpenUrl("https://user:secret@example.com/");
        result.Success.Should().BeFalse();
        result.FailureKind.Should().Be(BrowserFailureKind.InvalidUrl);
    }

    [Fact]
    public void LiveRegistryResolution_OnlyReturnsExistingExecutables()
    {
        var registered = BrowserDiscovery.GetRegisteredBrowserExecutables();
        foreach (var exe in registered)
        {
            System.IO.File.Exists(exe).Should().BeTrue();
        }

        var target = BrowserDiscovery.ResolveTarget();
        if (target != null)
        {
            System.IO.File.Exists(target.ExecutablePath).Should().BeTrue();
            target.Source.Should().NotBe(BrowserSelectionSource.None);
        }
    }
}
