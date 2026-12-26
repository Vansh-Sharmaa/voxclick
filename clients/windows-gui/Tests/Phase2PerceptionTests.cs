using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class Phase2PerceptionTests
{
    private static UiaElementInfo Uia(int id, string name, int x, int y, int w = 80, int h = 24, string role = "Button") => new()
    {
        Id = id,
        Name = name,
        Role = role,
        X = x,
        Y = y,
        Width = w,
        Height = h,
    };

    private static OcrLineResult OcrLine(string text, int left, int top, int w, int h, params string[] words)
    {
        var boxes = new List<OcrWordBox>();
        if (words.Length == 0) words = new[] { text };
        var cursor = left;
        var each = Math.Max(1, w / words.Length);
        foreach (var word in words)
        {
            boxes.Add(new OcrWordBox { Text = word, Left = cursor, Top = top, Width = each, Height = h });
            cursor += each;
        }
        return new OcrLineResult
        {
            Text = text,
            Left = left,
            Top = top,
            Width = w,
            Height = h,
            FirstWordX = boxes[0].Left + boxes[0].Width / 2,
            FirstWordY = boxes[0].Top + boxes[0].Height / 2,
            Words = boxes,
        };
    }

    [Fact]
    public void Fuse_Keeps_Uia_First_And_Drops_Duplicate_Ocr_Text()
    {
        var uia = new List<UiaElementInfo> { Uia(1, "Save", 10, 10) };
        var ocr = new List<OcrLineResult>
        {
            OcrLine("Save", 10, 10, 80, 24),
            OcrLine("Canvas", 200, 60, 90, 22),
        };

        var fused = PerceptionMap.Fuse(uia, ocr);

        fused.Should().HaveCount(2);
        fused[0].Id.Should().Be(1);
        fused[0].Name.Should().Be("Save");
        fused[0].Source.Should().Be(PerceptionMap.SourceUia);
        fused[1].Id.Should().Be(2);
        fused[1].Name.Should().Be("Canvas");
        fused[1].Source.Should().Be(PerceptionMap.SourceOcr);
    }

    [Fact]
    public void Fuse_Skips_Blank_And_Tiny_Candidates()
    {
        var uia = new List<UiaElementInfo>
        {
            Uia(1, "  ", 10, 10),
            Uia(2, "Tiny", 10, 10, w: 1, h: 1),
            Uia(3, "OK", 20, 20),
        };
        var ocr = new List<OcrLineResult>
        {
            OcrLine("x", 5, 5, 20, 20),
            OcrLine("Visible Text", 40, 40, 100, 24),
        };

        var fused = PerceptionMap.Fuse(uia, ocr);

        fused.Select(e => e.Name).Should().Equal("OK", "Visible Text");
    }

    [Fact]
    public void Fuse_Respects_Max_Limit()
    {
        var uia = Enumerable.Range(1, 10)
            .Select(i => Uia(i, $"Button {i}", 10, i * 30))
            .ToList();

        PerceptionMap.Fuse(uia, null, max: 4).Should().HaveCount(4);
        PerceptionMap.Fuse(uia, null, max: 0).Should().BeEmpty();
    }

    [Fact]
    public void Select_Ranks_Matching_Goal_First_And_Keeps_Order_On_Ties()
    {
        var elements = PerceptionMap.Fuse(new List<UiaElementInfo>
        {
            Uia(1, "Cancel", 10, 10),
            Uia(2, "Download Report", 10, 40),
            Uia(3, "Settings", 10, 70),
        }, null);

        var selected = PerceptionMap.Select(elements, "download the report", max: 1);
        selected.Should().ContainSingle();
        selected[0].Name.Should().Be("Download Report");

        var all = PerceptionMap.Select(elements, "nothing matches", max: 10);
        all.Select(e => e.Name).Should().Equal("Cancel", "Download Report", "Settings");
    }

    [Fact]
    public void Select_Uses_Context_Hint_For_Follow_Ups()
    {
        var elements = PerceptionMap.Fuse(new List<UiaElementInfo>
        {
            Uia(1, "Play", 10, 10),
            Uia(2, "Pause", 10, 40),
            Uia(3, "Symphony", 10, 70),
        }, null);

        var selected = PerceptionMap.Select(elements, "click this one", max: 1, context: "symphony");
        selected.Should().ContainSingle();
        selected[0].Name.Should().Be("Symphony");
    }

    [Fact]
    public void BuildJson_Emits_Fused_Fields_And_Only_Present_State()
    {
        var fused = PerceptionMap.Fuse(
            new List<UiaElementInfo>
            {
                new()
                {
                    Id = 1,
                    Name = "Mute",
                    Role = "Button",
                    X = 5,
                    Y = 6,
                    Width = 30,
                    Height = 20,
                    AutomationId = "muteBtn",
                    Enabled = false,
                },
            },
            new List<OcrLineResult> { OcrLine("Volume", 100, 20, 70, 20) });

        var json = PerceptionMap.BuildJson(fused);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        root.GetArrayLength().Should().Be(2);
        root[0].GetProperty("id").GetInt32().Should().Be(1);
        root[0].GetProperty("source").GetString().Should().Be("uia");
        root[0].GetProperty("automationId").GetString().Should().Be("muteBtn");
        root[0].GetProperty("enabled").GetBoolean().Should().BeFalse();
        root[0].TryGetProperty("checked", out _).Should().BeFalse();
        root[1].GetProperty("source").GetString().Should().Be("ocr");
        root[1].GetProperty("role").GetString().Should().Be("text");
    }

    [Fact]
    public void MatchOcr_Returns_Word_Center_And_Falls_Back_To_Line()
    {
        var fused = PerceptionMap.Fuse(null, new List<OcrLineResult>
        {
            OcrLine("Click Submit Now", 100, 50, 240, 24, "Click", "Submit", "Now"),
        });

        var word = PerceptionMap.MatchOcr(fused, "Submit");
        word.Should().NotBeNull();
        word!.X.Should().Be(100 + 80 + 40);
        word.Y.Should().Be(50 + 12);

        var candidate = fused[0];
        PerceptionMap.MatchInCandidate(candidate, "Now")!.X.Should().Be(100 + 160 + 40);
        PerceptionMap.MatchInCandidate(candidate, "Nonexistent Label").Should().BeNull();
    }

    [Fact]
    public void FindByName_Prefers_Uia_And_Can_Restrict_Source()
    {
        var fused = PerceptionMap.Fuse(
            new List<UiaElementInfo> { Uia(1, "Save", 10, 10) },
            new List<OcrLineResult> { OcrLine("Search", 200, 10, 80, 20) });

        PerceptionMap.FindByName(fused, "Save")!.Source.Should().Be(PerceptionMap.SourceUia);
        PerceptionMap.FindByName(fused, "Search")!.Source.Should().Be(PerceptionMap.SourceOcr);
        PerceptionMap.FindByName(fused, "Search", uiaOnly: true).Should().BeNull();
        PerceptionMap.FindByName(fused, "Save", ocrOnly: true).Should().BeNull();
    }

    [Theory]
    [InlineData("element", WaitConditionKind.Element, true)]
    [InlineData("appear", WaitConditionKind.Element, true)]
    [InlineData("", WaitConditionKind.Element, true)]
    [InlineData("text", WaitConditionKind.Text, true)]
    [InlineData("ocr", WaitConditionKind.Text, true)]
    [InlineData("window", WaitConditionKind.Window, true)]
    [InlineData("window-change", WaitConditionKind.WindowChange, true)]
    [InlineData("screen_change", WaitConditionKind.ScreenChange, true)]
    [InlineData("diff", WaitConditionKind.ScreenChange, true)]
    [InlineData("bogus", WaitConditionKind.Element, false)]
    public void WaitForPolicy_Parses_Condition_Aliases(string raw, WaitConditionKind expected, bool ok)
    {
        WaitForPolicy.TryParseCondition(raw, out var kind).Should().Be(ok);
        kind.Should().Be(expected);
    }

    [Theory]
    [InlineData(null, 3000)]
    [InlineData(10, 100)]
    [InlineData(2500, 2500)]
    [InlineData(999999, 8000)]
    public void WaitForPolicy_Clamps_Timeout(int? raw, int expected)
    {
        WaitForPolicy.NormalizeTimeout(raw).Should().Be(expected);
    }

    [Fact]
    public void WaitForPolicy_Matches_Window_Titles_And_NeedsTarget()
    {
        WaitForPolicy.WindowMatches("Report - Notepad", "Notepad").Should().BeTrue();
        WaitForPolicy.WindowMatches("Settings", "Notepad").Should().BeFalse();
        WaitForPolicy.WindowMatches("", "Notepad").Should().BeFalse();
        WaitForPolicy.NeedsTarget(WaitConditionKind.Window).Should().BeTrue();
        WaitForPolicy.NeedsTarget(WaitConditionKind.Text).Should().BeTrue();
        WaitForPolicy.NeedsTarget(WaitConditionKind.Element).Should().BeTrue();
        WaitForPolicy.NeedsTarget(WaitConditionKind.WindowChange).Should().BeFalse();
        WaitForPolicy.NeedsTarget(WaitConditionKind.ScreenChange).Should().BeFalse();
    }

    [Fact]
    public void ScreenDiff_ChangedFraction_Computes_Changed_Cells()
    {
        const int cols = 4, rows = 2;
        var before = new byte[cols * rows * 4];
        var after = new byte[cols * rows * 4];
        // Change one cell (index 0) strongly, keep the rest identical.
        after[0] = 200;
        after[1] = 10;
        after[2] = 10;

        ScreenDiff.ChangedFraction(before, after, cols, rows).Should().BeApproximately(1.0 / 8.0, 0.0001);
        ScreenDiff.IsChanged(before, after, cols, rows).Should().BeTrue();
        ScreenDiff.IsChanged(before, before, cols, rows).Should().BeFalse();
    }

    [Fact]
    public void ScreenDiff_Respects_Tolerance_Region_And_Invalid_Frames()
    {
        const int cols = 4, rows = 2;
        var before = new byte[cols * rows * 4];
        var after = new byte[cols * rows * 4];
        // Cell 0 delta 10 is below the default tolerance 24.
        after[0] = 10;
        ScreenDiff.ChangedFraction(before, after, cols, rows).Should().Be(0);
        ScreenDiff.ChangedFraction(before, after, cols, rows, tolerance: 5).Should().BeApproximately(1.0 / 8.0, 0.0001);

        // A large change outside the requested sub-region is ignored.
        after[0] = 0;
        after[(1 * cols + 3) * 4] = 255;
        ScreenDiff.ChangedFraction(before, after, cols, rows, startCol: 0, startRow: 0, endCol: 2, endRow: 2).Should().Be(0);
        ScreenDiff.ChangedFraction(before, after, cols, rows, startCol: 2, endCol: 4).Should().BeApproximately(1.0 / 4.0, 0.0001);

        // Invalid frames are treated as fully changed so broken capture never looks stable.
        ScreenDiff.ChangedFraction(null, after, cols, rows).Should().Be(1.0);
        ScreenDiff.ChangedFraction(before, new byte[3], cols, rows).Should().Be(1.0);
        ScreenDiff.ChangedFraction(before, after, 0, 0).Should().Be(1.0);
        ScreenDiff.ChangedFraction(before, after, cols, rows, startCol: 3, endCol: 1).Should().Be(0);
    }

    [Fact]
    public void ScreenDiff_Hash_Is_Stable_And_Sensitive_To_Pixels()
    {
        var a = new byte[32 * 18 * 4];
        var b = (byte[])a.Clone();
        b[100] = 7;

        ScreenDiff.Hash(a).Should().Be(ScreenDiff.Hash((byte[])a.Clone()));
        ScreenDiff.Hash(a).Should().NotBe(ScreenDiff.Hash(b));
        ScreenDiff.Hash(null).Should().Be(0);
        ScreenDiff.Hash(Array.Empty<byte>()).Should().Be(0);
    }

    [Fact]
    public void LocalGrounderConfig_Normalizes_Urls_And_Settings()
    {
        LocalGrounderConfig.NormalizeUrl("").Should().Be("");
        LocalGrounderConfig.NormalizeUrl("not a url").Should().Be("");
        LocalGrounderConfig.NormalizeUrl("ftp://127.0.0.1:9000").Should().Be("");
        LocalGrounderConfig.NormalizeUrl("http://127.0.0.1:9000").Should().Be("http://127.0.0.1:9000/chat/completions");
        LocalGrounderConfig.NormalizeUrl("http://127.0.0.1:9000/").Should().Be("http://127.0.0.1:9000/chat/completions");
        LocalGrounderConfig.NormalizeUrl("http://127.0.0.1:9000/v1").Should().Be("http://127.0.0.1:9000/v1/chat/completions");
        LocalGrounderConfig.NormalizeUrl("http://127.0.0.1:9000/v1/chat/completions").Should().Be("http://127.0.0.1:9000/v1/chat/completions");

        var config = LocalGrounderConfig.FromSettings("http://127.0.0.1:9000", " ", 10);
        config.Enabled.Should().BeTrue();
        config.Model.Should().Be("ui-tars");
        config.TimeoutMs.Should().Be(200);
        LocalGrounderConfig.FromSettings(null).Enabled.Should().BeFalse();
    }

    [Fact]
    public void LocalGrounder_BuildRequestPayload_Includes_Model_Target_And_Image()
    {
        var payload = LocalGrounder.BuildRequestPayload("ui-tars", "Submit button", "QUJD");
        using var doc = JsonDocument.Parse(payload);
        var root = doc.RootElement;
        root.GetProperty("model").GetString().Should().Be("ui-tars");
        root.GetProperty("stream").GetBoolean().Should().BeFalse();
        var content = root.GetProperty("messages")[0].GetProperty("content");
        content[0].GetProperty("text").GetString().Should().Contain("Submit button");
        content[1].GetProperty("image_url").GetProperty("url").GetString().Should().Be("data:image/jpeg;base64,QUJD");
    }

    [Fact]
    public void LocalGrounder_Parses_Json_Envelopes_And_Reasoning_Fallback()
    {
        var bounds = new global::Windows.Graphics.RectInt32(0, 0, 2000, 1000);

        var direct = LocalGrounder.ParseChatResponse(
            "{\"choices\":[{\"message\":{\"content\":\"{\\\"found\\\":true,\\\"point\\\":[100,50],\\\"space\\\":\\\"norm1000\\\"}\"}}]}",
            1000, 500, bounds, "Save");
        direct.Should().NotBeNull();
        direct!.Found.Should().BeTrue();
        direct.ScreenX.Should().Be(200);
        direct.ScreenY.Should().Be(50);

        var reasoning = LocalGrounder.ParseChatResponse(
            "{\"choices\":[{\"message\":{\"content\":\"\",\"reasoning_content\":\"{\\\"found\\\":true,\\\"x\\\":500,\\\"y\\\":500,\\\"space\\\":\\\"norm1000\\\"}\"}}]}",
            1000, 1000, new global::Windows.Graphics.RectInt32(0, 0, 1000, 1000), "OK");
        reasoning.Should().NotBeNull();
        reasoning!.ScreenX.Should().Be(500);
        reasoning.ScreenY.Should().Be(500);
    }

    [Fact]
    public void LocalGrounder_Parses_OmniParser_Element_Lists()
    {
        var payload =
            "{\"choices\":[{\"message\":{\"content\":\"{\\\"elements\\\":[" +
            "{\\\"label\\\":\\\"Cancel\\\",\\\"bbox\\\":[0,0,100,40]}," +
            "{\\\"label\\\":\\\"Submit Order\\\",\\\"bbox\\\":[400,200,600,260]}]}\"}}]}";
        var result = LocalGrounder.ParseChatResponse(
            payload, 1000, 1000, new global::Windows.Graphics.RectInt32(0, 0, 1000, 1000), "Submit Order");

        result.Should().NotBeNull();
        result!.Found.Should().BeTrue();
        result.ScreenX.Should().Be(500);
        result.ScreenY.Should().Be(230);
    }

    [Fact]
    public void LocalGrounder_Parses_UiTars_Text_Actions()
    {
        var bounds = new global::Windows.Graphics.RectInt32(0, 0, 1000, 1000);
        var box = LocalGrounder.ParseChatResponse(
            "{\"choices\":[{\"message\":{\"content\":\"click(start_box='<|box_start|>(250,750)<|box_end|>')\"}}]}",
            1000, 1000, bounds, "target");
        box.Should().NotBeNull();
        box!.ScreenX.Should().Be(250);
        box.ScreenY.Should().Be(750);

        var click = LocalGrounder.ParseChatResponse(
            "{\"choices\":[{\"message\":{\"content\":\"click(100, 200)\"}}]}",
            1000, 1000, bounds, "target");
        click.Should().NotBeNull();
        click!.ScreenX.Should().Be(100);
        click.ScreenY.Should().Be(200);
    }

    [Fact]
    public async Task LocalGrounder_TryGroundAsync_Uses_Endpoint_And_Is_Silent_On_Failure()
    {
        var config = LocalGrounderConfig.FromSettings("http://127.0.0.1:9000");
        var bounds = new global::Windows.Graphics.RectInt32(10, 20, 1000, 500);
        var body = "{\"choices\":[{\"message\":{\"content\":\"{\\\"found\\\":true,\\\"x\\\":500,\\\"y\\\":500,\\\"space\\\":\\\"norm1000\\\"}\"}}]}";
        var handler = new StaticHandler(body, HttpStatusCode.OK);

        var result = await LocalGrounder.TryGroundAsync(
            config, "Submit", "QUJD", 1000, 500, bounds, CancellationToken.None, handler);

        handler.Calls.Should().Be(1);
        handler.LastUri.Should().Be("http://127.0.0.1:9000/chat/completions");
        result.Should().NotBeNull();
        result!.ScreenX.Should().Be(510);
        result.ScreenY.Should().Be(270);

        var failing = new StaticHandler("error", HttpStatusCode.InternalServerError);
        (await LocalGrounder.TryGroundAsync(
            config, "Submit", "QUJD", 1000, 500, bounds, CancellationToken.None, failing)).Should().BeNull();

        var disabled = new StaticHandler(body, HttpStatusCode.OK);
        (await LocalGrounder.TryGroundAsync(
            LocalGrounderConfig.FromSettings(""), "Submit", "QUJD", 1000, 500, bounds, CancellationToken.None, disabled)).Should().BeNull();
        disabled.Calls.Should().Be(0);
    }

    [Fact]
    public void DynamicAgent_Parses_WaitFor_Action_And_Serializes_Schema()
    {
        var action = DynamicAgent.ParseActionJson(
            "{\"reply\":\"Waiting\",\"action\":{\"type\":\"wait_for\",\"condition\":\"text\",\"target\":\"Saved\",\"timeout_ms\":2500}}");

        action.Should().NotBeNull();
        action!.Type.Should().Be("wait_for");
        action.Condition.Should().Be("text");
        action.Target.Should().Be("Saved");
        action.TimeoutMs.Should().Be(2500);

        var schemaJson = JsonSerializer.Serialize(DynamicAgent.ResponseSchema());
        schemaJson.Should().Contain("wait_for");
        schemaJson.Should().Contain("\"condition\"");
        schemaJson.Should().Contain("\"timeoutMs\"");
    }

    [Fact]
    public void DynamicAgent_ActionSignature_Includes_Wait_Condition_And_Timeout()
    {
        var first = DynamicAgent.ActionSignature(new AgentAction
        {
            Type = "wait_for",
            Condition = "element",
            Target = "Done",
            TimeoutMs = 1000,
        });
        var second = DynamicAgent.ActionSignature(new AgentAction
        {
            Type = "wait_for",
            Condition = "text",
            Target = "Done",
            TimeoutMs = 1000,
        });
        var third = DynamicAgent.ActionSignature(new AgentAction
        {
            Type = "wait_for",
            Condition = "element",
            Target = "Done",
            TimeoutMs = 2000,
        });

        first.Should().NotBe(second);
        first.Should().NotBe(third);
    }

    private sealed class StaticHandler : HttpMessageHandler
    {
        private readonly string _body;
        private readonly HttpStatusCode _status;

        public StaticHandler(string body, HttpStatusCode status)
        {
            _body = body;
            _status = status;
        }

        public int Calls { get; private set; }
        public string LastUri { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastUri = request.RequestUri?.ToString();
            return Task.FromResult(new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
