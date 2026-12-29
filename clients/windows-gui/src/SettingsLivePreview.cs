using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using VoxClick.Windows;

namespace VoxClick.Windows.UI;

/// <summary>
/// Live interactive preview card used at the top of the Appearance (Preferences),
/// Voice and Privacy pages. Shows a mini notch capsule with the real
/// <see cref="MascotFace"/> inside and updates immediately when the voice style,
/// mascot outfit, notch theme/shape/material, opacity or blackout mode changes.
/// </summary>
internal sealed class SettingsPreviewCard
{
    private readonly MascotFace _face;
    private readonly Border _notch;
    private readonly Border _badge;
    private readonly TextBlock _badgeText;
    private readonly TextBlock _caption;
    private readonly TextBlock _detail;
    private readonly TextBlock _stateLine;

    private string _outfit = "None";
    private string _voiceStyle = "";
    private string _theme = "Terminal";
    private string _shape = "Notch";
    private string _material = "Solid";
    private int _opacity = 98;
    private bool _blackout;

    public Border Root { get; }

    public SettingsPreviewCard(string? caption = null, string? sampleText = null, bool showHearSample = true)
    {
        _face = new MascotFace(1.5);
        _face.Root.HorizontalAlignment = HorizontalAlignment.Center;
        _face.Root.VerticalAlignment = VerticalAlignment.Center;

        _badgeText = UiKit.Text("PRIVATE", UiTextStyle.Caption);
        _badgeText.FontSize = 9;
        _badgeText.Foreground = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x6B, 0x8B));
        _badge = new Border
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0x33, 0x00, 0x00, 0x00)),
            CornerRadius = new CornerRadius(UiTokens.RadiusSmall),
            Padding = new Thickness(5, 1, 5, 1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 6, 0),
            Visibility = Visibility.Collapsed,
            Child = _badgeText,
        };

        var capsuleContent = new Grid();
        capsuleContent.Children.Add(_face.Root);
        capsuleContent.Children.Add(_badge);

        _notch = new Border
        {
            Width = 176,
            Height = 64,
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = capsuleContent,
        };

        _caption = UiKit.Text(caption ?? "Live preview", UiTextStyle.Caption, wrap: true);
        _detail = UiKit.Text("", UiTextStyle.Meta, wrap: true);
        _stateLine = UiKit.Text("", UiTextStyle.Caption, wrap: true);

        var info = new StackPanel
        {
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _caption, _detail, _stateLine },
        };

        var grid = new Grid { ColumnSpacing = UiTokens.Space3 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_notch, 0);
        Grid.SetColumn(info, 1);
        grid.Children.Add(_notch);
        grid.Children.Add(info);

        var body = new StackPanel { Spacing = UiTokens.Space3 };
        body.Children.Add(grid);

        if (showHearSample)
        {
            var hear = SettingsUi.SmallButton("Hear Sample", () =>
            {
                var state = App.Current.GetService<AppState>();
                try
                {
                    state?.PlayTestReply();
                }
                catch
                {
                    // Never let a missing speech engine break the settings page.
                }
            }, AppIconKind.Speaker, primary: true);
            hear.HorizontalAlignment = HorizontalAlignment.Left;
            body.Children.Add(hear);
            if (!string.IsNullOrWhiteSpace(sampleText))
            {
                body.Children.Add(UiKit.Text(sampleText!, UiTextStyle.Caption, wrap: true));
            }
        }

        Root = UiKit.Card(body, padding: 14, radius: UiTokens.RadiusLarge, raised: false, bordered: true);
        Refresh();
    }

    public void SetOutfit(string? outfit)
    {
        _outfit = string.IsNullOrWhiteSpace(outfit) ? "None" : outfit!.Trim();
        Refresh();
    }

    public void SetVoiceStyle(string? voiceStyle)
    {
        _voiceStyle = (voiceStyle ?? "").Trim().ToLowerInvariant();
        Refresh();
    }

    public void SetTheme(string? theme)
    {
        _theme = string.Equals(theme, "Nixi", StringComparison.OrdinalIgnoreCase) ? "Nixi" : "Terminal";
        Refresh();
    }

    public void SetShape(string? shape)
    {
        _shape = string.Equals(shape, "Island", StringComparison.OrdinalIgnoreCase) ? "Island" : "Notch";
        Refresh();
    }

    public void SetMaterial(string? material)
    {
        _material = string.Equals(material, "Glass", StringComparison.OrdinalIgnoreCase) ? "Glass" : "Solid";
        Refresh();
    }

    public void SetOpacityPercent(int percent)
    {
        _opacity = Math.Clamp(percent, 30, 100);
        Refresh();
    }

    public void SetBlackout(bool enabled)
    {
        _blackout = enabled;
        Refresh();
    }

    public void SetCaption(string? caption)
    {
        _caption.Text = caption ?? "";
    }

    private void Refresh()
    {
        // Keep the face in its resting ("Answer") state and only apply the
        // cosmetic outfit/voice-style tweaks so the preview is stable.
        _face.Update(HudState.Answer, 0, 0, blinking: false, heart: false, musicPlaying: false,
            outfit: _outfit, voiceStyle: _voiceStyle);

        var nixi = string.Equals(_theme, "Nixi", StringComparison.OrdinalIgnoreCase);
        var glass = string.Equals(_material, "Glass", StringComparison.OrdinalIgnoreCase);
        var island = string.Equals(_shape, "Island", StringComparison.OrdinalIgnoreCase);

        var opacityFactor = Math.Clamp(_opacity, 30, 100) / 100.0;
        var baseAlpha = glass ? 190.0 : 255.0;
        var alpha = (byte)Math.Clamp(Math.Round(baseAlpha * opacityFactor), 60, 255);

        var fill = nixi
            ? global::Windows.UI.Color.FromArgb(alpha, 0x10, 0x22, 0x3E)
            : global::Windows.UI.Color.FromArgb(alpha, 0x0B, 0x0B, 0x0D);
        _notch.Background = new SolidColorBrush(fill);
        _notch.CornerRadius = new CornerRadius(island ? 31 : 16);
        _notch.Width = island ? 144 : 176;

        var border = _blackout
            ? global::Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x6B, 0x8B)
            : nixi
                ? global::Windows.UI.Color.FromArgb(0xFF, 0x4C, 0x8D, 0xF5)
                : global::Windows.UI.Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF);
        _notch.BorderBrush = new SolidColorBrush(border);
        _badge.Visibility = _blackout ? Visibility.Visible : Visibility.Collapsed;

        _detail.Text = $"{_theme} · {_shape} · {_material} · {_opacity}% · Outfit: {_outfit}";
        var styleLabel = string.IsNullOrWhiteSpace(_voiceStyle) ? "Default (terse)" : _voiceStyle;
        _stateLine.Text = _blackout
            ? $"Blackout is on — local-only. Voice style: {styleLabel}."
            : $"Voice style: {styleLabel}.";
    }
}

/// <summary>
/// Unified Privacy &amp; Blackout dashboard card shared by the Privacy and
/// Memory &amp; Privacy pages. Shows live Blackout mode status, what stays
/// local vs. what is blocked, a summary from the brain's privacy report
/// (<c>privacy_center.collect_report</c> via <c>BrainCli</c>) and one-click
/// actions: Export Support Bundle, Clear Lessons and Memory Decay.
/// </summary>
internal sealed class PrivacyBlackoutDashboard
{
    private readonly AppState? _state;
    private readonly Func<XamlRoot?> _xamlRoot;
    private readonly Func<Task>? _refreshSiblings;
    private readonly bool _autoLoadReport;

    private readonly SettingsPreviewCard _preview;
    private readonly Border _statusBanner;
    private readonly TextBlock _statusText;
    private readonly TextBlock _reportText;
    private readonly Border _actionBanner;
    private readonly TextBlock _actionText;

    private bool _busy;

    public Border Root { get; }

    public PrivacyBlackoutDashboard(
        AppState? state,
        Func<XamlRoot?> xamlRoot,
        Func<Task>? refreshSiblings = null,
        bool autoLoadReport = true,
        string? intro = null)
    {
        _state = state;
        _xamlRoot = xamlRoot;
        _refreshSiblings = refreshSiblings;
        _autoLoadReport = autoLoadReport;

        _preview = new SettingsPreviewCard(
            "Live Blackout preview — updates the moment you toggle Blackout mode.",
            showHearSample: false);

        var notch = NotchTaskStore.Load();
        _preview.SetTheme(notch.NotchTheme);
        _preview.SetShape(notch.NotchShape);
        _preview.SetMaterial(notch.NotchMaterial);
        _preview.SetOpacityPercent(notch.OpacityPercent);
        _preview.SetOutfit(notch.Outfit);
        _preview.SetVoiceStyle(state?.VoiceStyle ?? "");
        _preview.SetBlackout(state?.Blackout ?? false);

        _statusBanner = UiKit.StatusBanner(out _statusText, "", UiStatusTone.Neutral);
        _reportText = UiKit.Text("Loading local privacy summary…", UiTextStyle.Caption, wrap: true);

        var localList = new StackPanel { Spacing = 4 };
        localList.Children.Add(UiKit.Text("Stays on this PC: memory facts, per-app notes, routines, activity, usage and logs.", UiTextStyle.Body, wrap: true));
        localList.Children.Add(UiKit.Text("Blocked while Blackout is on: cloud LLM providers, CloudSpeech/Azure voice and outbound network tools (browser, web search).", UiTextStyle.Body, wrap: true));
        localList.Children.Add(UiKit.Text("Leaves only when you trigger an action: active audio, transcripts or screen context sent straight to your configured provider.", UiTextStyle.Body, wrap: true));

        _actionBanner = UiKit.StatusBanner(out _actionText, "", UiStatusTone.Neutral);
        _actionBanner.Visibility = Visibility.Collapsed;

        var exportButton = SettingsUi.SmallButton("Export Support Bundle", () => { _ = ExportSupportBundleAsync(); }, AppIconKind.Folder);
        var clearLessonsButton = SettingsUi.SmallButton("Clear Lessons", () => { _ = ClearLessonsAsync(); }, AppIconKind.Trash);
        var decayButton = SettingsUi.SmallButton("Memory Decay", () => { _ = RunMemoryDecayAsync(); }, AppIconKind.Refresh);
        var refreshButton = SettingsUi.SmallButton("Refresh", () => { _ = RefreshReportAsync(); }, AppIconKind.Refresh);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = UiTokens.Space2,
        };
        actions.Children.Add(exportButton);
        actions.Children.Add(clearLessonsButton);
        actions.Children.Add(decayButton);
        actions.Children.Add(refreshButton);

        var body = new StackPanel { Spacing = 12 };
        if (!string.IsNullOrWhiteSpace(intro))
        {
            body.Children.Add(UiKit.Text(intro!, UiTextStyle.Caption, wrap: true));
        }
        body.Children.Add(_preview.Root);
        body.Children.Add(_statusBanner);
        body.Children.Add(localList);
        body.Children.Add(_reportText);
        body.Children.Add(actions);
        body.Children.Add(_actionBanner);

        Root = SettingsUi.Card(
            "Privacy & Blackout",
            "Live privacy status, what is blocked or kept local, and one-click cleanup actions.",
            body);

        SyncFromState();
        if (_autoLoadReport)
        {
            Root.Loaded += (_, _) => { _ = RefreshReportAsync(); };
        }
    }

    /// <summary>Refreshes the preview and status banner from AppState.</summary>
    public void SyncFromState(bool? blackoutOverride = null)
    {
        var blackout = blackoutOverride ?? _state?.Blackout ?? false;
        _preview.SetBlackout(blackout);
        _preview.SetVoiceStyle(_state?.VoiceStyle ?? "");
        UiKit.SetStatusBanner(
            _statusBanner,
            _statusText,
            blackout
                ? "Blackout mode: ON — local-only. Cloud speech and outbound network tools are blocked."
                : "Blackout mode: OFF — VoxClick can use your configured cloud provider when you trigger an action.",
            blackout ? UiStatusTone.Success : UiStatusTone.Neutral);
        _statusBanner.Visibility = Visibility.Visible;
    }

    /// <summary>Fetches privacy_center.collect_report through the brain CLI.</summary>
    public async Task RefreshReportAsync()
    {
        try
        {
            var res = await BrainCli.RunAsync("privacy", "report", "--json");
            if (res == null)
            {
                _reportText.Text = "Privacy summary unavailable (brain CLI not found). Status above is still live.";
                return;
            }
            if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.Stdout))
            {
                _reportText.Text = "Could not load privacy summary: " +
                    (string.IsNullOrWhiteSpace(res.Stderr) ? "unknown error" : res.Stderr.Trim());
                return;
            }
            using var doc = JsonDocument.Parse(res.Stdout);
            ApplyReport(doc.RootElement);
        }
        catch (Exception ex)
        {
            _reportText.Text = "Could not load privacy summary: " + ex.Message;
        }
    }

    /// <summary>Applies an already-parsed privacy report root (used by Memory &amp; Privacy).</summary>
    public void ApplyReport(JsonElement root)
    {
        try
        {
            var active = 0;
            var proposals = 0;
            if (root.TryGetProperty("memory", out var mem) && mem.ValueKind == JsonValueKind.Object)
            {
                if (mem.TryGetProperty("active_count", out var ac) && ac.ValueKind == JsonValueKind.Number)
                    active = ac.GetInt32();
                if (mem.TryGetProperty("proposals_count", out var pc) && pc.ValueKind == JsonValueKind.Number)
                    proposals = pc.GetInt32();
            }

            var noteApps = 0;
            if (root.TryGetProperty("app_notes", out var notes) && notes.ValueKind == JsonValueKind.Object)
            {
                foreach (var _ in notes.EnumerateObject()) noteApps++;
            }

            var activity = 0;
            if (root.TryGetProperty("activity_count", out var act) && act.ValueKind == JsonValueKind.Number)
                activity = act.GetInt32();

            var mcp = 0;
            if (root.TryGetProperty("mcp_servers", out var servers) && servers.ValueKind == JsonValueKind.Array)
                mcp = servers.GetArrayLength();

            var routines = 0;
            if (root.TryGetProperty("routines", out var rout) && rout.ValueKind == JsonValueKind.Object &&
                rout.TryGetProperty("total", out var total) && total.ValueKind == JsonValueKind.Number)
                routines = total.GetInt32();

            _reportText.Text =
                $"Local data: {active} remembered fact(s), {proposals} proposed, {noteApps} app(s) with notes, " +
                $"{routines} routine(s), {activity} activity record(s), {mcp} MCP connection(s).";
        }
        catch (Exception ex)
        {
            _reportText.Text = "Privacy summary: " + ex.Message;
        }
    }

    private void BeginAction(string message)
    {
        _busy = true;
        _actionBanner.Visibility = Visibility.Visible;
        UiKit.SetStatusBanner(_actionBanner, _actionText, message, UiStatusTone.Pending);
    }

    private void FinishAction(string message, UiStatusTone tone)
    {
        _busy = false;
        _actionBanner.Visibility = Visibility.Visible;
        UiKit.SetStatusBanner(_actionBanner, _actionText, message, tone);
    }

    private async Task ExportSupportBundleAsync()
    {
        if (_busy) return;
        BeginAction("Exporting a redacted support bundle…");
        try
        {
            var res = await BrainCli.RunAsync("privacy", "support-bundle", "--json");
            if (res != null && res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.Stdout))
            {
                var path = "";
                try
                {
                    using var doc = JsonDocument.Parse(res.Stdout);
                    if (doc.RootElement.TryGetProperty("path", out var p))
                    {
                        path = p.GetString() ?? "";
                    }
                }
                catch
                {
                    // Fall back to plain text output below.
                }
                if (string.IsNullOrWhiteSpace(path)) path = res.Stdout.Trim();
                FinishAction($"Support bundle saved to {path}", UiStatusTone.Success);
                return;
            }

            // Fallback: write a text-free local summary if the brain CLI is unavailable.
            var notch = NotchTaskStore.Load();
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "VoxClick");
            System.IO.Directory.CreateDirectory(dir);
            var bundlePath = System.IO.Path.Combine(dir, "support-bundle.json");
            var payload = new
            {
                timestampUtc = DateTime.UtcNow.ToString("o"),
                appVersion = typeof(SettingsWindow).Assembly.GetName().Version?.ToString() ?? "unknown",
                osVersion = Environment.OSVersion.VersionString,
                architecture = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
                blackout = _state?.Blackout ?? false,
                provider = _state?.Provider ?? "",
                model = _state?.Model ?? "",
                mode = notch.CoreMode,
            };
            var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
            await System.IO.File.WriteAllTextAsync(bundlePath, json);
            FinishAction($"Support bundle saved to {bundlePath} (local summary).", UiStatusTone.Success);
        }
        catch (Exception ex)
        {
            FinishAction("Export failed: " + ex.Message, UiStatusTone.Error);
        }
    }

    private async Task ClearLessonsAsync()
    {
        if (_busy) return;
        var root = _xamlRoot();
        if (root == null) return;
        if (!await UiKit.ShowConfirm("Clear all reflection lessons VoxClick has learned?", root)) return;

        BeginAction("Clearing learned lessons…");
        try
        {
            var res = await BrainCli.RunAsync("lessons", "clear", "--json");
            if (res == null)
            {
                FinishAction("Brain CLI is not available, so lessons could not be cleared.", UiStatusTone.Error);
                return;
            }
            if (res.ExitCode != 0)
            {
                FinishAction("Clear lessons failed: " +
                    (string.IsNullOrWhiteSpace(res.Stderr) ? "unknown error" : res.Stderr.Trim()), UiStatusTone.Error);
                return;
            }
            FinishAction("Learned lessons cleared.", UiStatusTone.Success);
            await RefreshReportAsync();
            if (_refreshSiblings != null) await _refreshSiblings();
        }
        catch (Exception ex)
        {
            FinishAction("Clear lessons failed: " + ex.Message, UiStatusTone.Error);
        }
    }

    private async Task RunMemoryDecayAsync()
    {
        if (_busy) return;
        BeginAction("Applying memory decay to old facts…");
        try
        {
            var res = await BrainCli.RunAsync("memory", "decay", "--json");
            if (res == null)
            {
                FinishAction("Brain CLI is not available, so memory decay could not run.", UiStatusTone.Error);
                return;
            }
            if (res.ExitCode != 0)
            {
                FinishAction("Memory decay failed: " +
                    (string.IsNullOrWhiteSpace(res.Stderr) ? "unknown error" : res.Stderr.Trim()), UiStatusTone.Error);
                return;
            }
            var summary = FormatDecaySummary(res.Stdout);
            FinishAction(summary, UiStatusTone.Success);
            await RefreshReportAsync();
            if (_refreshSiblings != null) await _refreshSiblings();
        }
        catch (Exception ex)
        {
            FinishAction("Memory decay failed: " + ex.Message, UiStatusTone.Error);
        }
    }

    private static string FormatDecaySummary(string stdout)
    {
        var text = (stdout ?? "").Trim();
        if (string.IsNullOrEmpty(text)) return "Memory decay finished.";
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            int checkedFacts = -1, decayed = -1;
            if (root.TryGetProperty("checked", out var c) && c.ValueKind == JsonValueKind.Number) checkedFacts = c.GetInt32();
            if (root.TryGetProperty("decayed", out var d) && d.ValueKind == JsonValueKind.Number) decayed = d.GetInt32();
            if (checkedFacts >= 0 || decayed >= 0)
            {
                return $"Memory decay finished: checked {Math.Max(checkedFacts, 0)} fact(s), decayed {Math.Max(decayed, 0)}.";
            }
        }
        catch
        {
            // Plain-text output is fine to show as-is.
        }
        return "Memory decay finished: " + text.Split('\n')[0].Trim();
    }
}
