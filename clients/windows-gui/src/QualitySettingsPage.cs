using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace VoxClick.Windows.UI;

/// <summary>
/// The Quality page: every eval suite's pass rate against its floor, from the
/// brain's own <c>quality</c> op (the same suites and floors CI gates on).
/// Read-only; the button re-runs them in the brain.
/// </summary>
public sealed partial class QualitySettingsPage : Page
{
    private readonly AppState _state;
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly TextBlock _status;
    private readonly Button _run;

    public QualitySettingsPage(AppState state)
    {
        _state = state;
        _run = SettingsUi.SmallButton(Loc.Get("qualitysettings.run"), Run, AppIconKind.Refresh, primary: true);
        _status = UiKit.Text(Loc.Get("qualitysettings.status"), UiTextStyle.Secondary, wrap: true);
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        var header = new StackPanel { Spacing = 6 };
        header.Children.Add(_run);
        header.Children.Add(_status);

        Content = SettingsUi.Page(
            Loc.Get("qualitysettings.title"),
            Loc.Get("qualitysettings.subtitle"),
            SettingsUi.Card("", null, header, _rows));

        _ = RunAsync();
    }

    private void Run() => _ = RunAsync();

    private async Task RunAsync()
    {
        _run.IsEnabled = false;
        _status.Text = Loc.Get("qualitysettings.running");
        _rows.Children.Clear();
        try
        {
            // Running every suite takes longer than a plain op.
            var reply = await BrainControl.CallAsync(_state.BrainUrl, "quality", timeoutMs: 120000);
            if (!reply.Ok)
            {
                _status.Text = reply.Error ?? Loc.Get("qualitysettings.noBrain");
                return;
            }

            Render(reply.Value);
            _status.Text = Loc.Get("qualitysettings.note");
        }
        finally
        {
            _run.IsEnabled = true;
        }
    }

    private static string Str(JsonElement row, string name) =>
        row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private void Render(JsonElement root)
    {
        var overall = root.TryGetProperty("overall", out var o) && o.ValueKind == JsonValueKind.Number ? o.GetDouble() : 0;
        var passed = root.TryGetProperty("passed", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 0;
        var total = root.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : 0;
        var ok = root.TryGetProperty("ok", out var k) && k.ValueKind == JsonValueKind.True;

        _status.Text = Loc.Format("qualitysettings.overall", passed, total, overall.ToString("P0")) + " · "
            + Loc.Get(ok ? "qualitysettings.allHold" : "qualitysettings.belowFloor");
        _status.Foreground = UiKit.Brush(ok ? "AppTextSecondaryBrush" : "AppTextPrimaryBrush");
        _status.FontWeight = ok ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold;

        if (!root.TryGetProperty("suites", out var suites) || suites.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var suite in suites.EnumerateArray())
        {
            var name = Str(suite, "name");
            var rate = suite.TryGetProperty("rate", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetDouble() : 0;
            var floor = suite.TryGetProperty("floor", out var f) && f.ValueKind == JsonValueKind.Number ? f.GetDouble() : 0;
            var suiteOk = suite.TryGetProperty("ok", out var so) && so.ValueKind == JsonValueKind.True;
            var sp = suite.TryGetProperty("passed", out var spv) && spv.ValueKind == JsonValueKind.Number ? spv.GetInt32() : 0;
            var st = suite.TryGetProperty("total", out var stv) && stv.ValueKind == JsonValueKind.Number ? stv.GetInt32() : 0;

            var row = new StackPanel { Spacing = 2 };
            var title = new TextBlock { TextWrapping = TextWrapping.Wrap };
            title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
            {
                Text = (suiteOk ? "✓ " : "✗ ") + name,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = UiKit.Brush(suiteOk ? "AppTextPrimaryBrush" : "AppTextPrimaryBrush"),
            });
            title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
            {
                Text = $"  {sp}/{st}  {rate:P0}" + (floor > 0 ? " " + Loc.Format("qualitysettings.floor", floor.ToString("P0")) : ""),
                Foreground = UiKit.Brush("AppTextSecondaryBrush"),
            });
            row.Children.Add(title);

            if (suite.TryGetProperty("failures", out var failures) && failures.ValueKind == JsonValueKind.Array
                && failures.GetArrayLength() > 0)
            {
                foreach (var failure in failures.EnumerateArray())
                {
                    row.Children.Add(UiKit.Text(Loc.Get("qualitysettings.failed") + (failure.GetString() ?? ""), UiTextStyle.Caption, wrap: true));
                }
            }

            _rows.Children.Add(UiKit.Card(row, padding: 10, radius: UiTokens.RadiusMedium));
        }
    }
}
