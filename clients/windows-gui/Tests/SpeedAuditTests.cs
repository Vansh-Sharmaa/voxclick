using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class SpeedAuditTests
{
    // ---- S3.1 evidence-ranked destination resolution ----

    [Fact]
    public void Installed_App_Outranks_Web_Table()
    {
        var destination = DestinationResolver.Resolve("whatsapp", new DestinationEvidence
        {
            InstalledAppName = "WhatsApp",
            WebUrl = "https://web.whatsapp.com",
        });

        destination.Kind.Should().Be(DestinationKind.App);
        destination.Source.Should().Be(DestinationSource.InstalledApp);
        destination.Intent.Should().Be(DestinationIntent.App);
        destination.MatchedName.Should().Be("WhatsApp");
    }

    [Fact]
    public void Running_Window_Outranks_Installed_App()
    {
        var destination = DestinationResolver.Resolve("whatsapp", new DestinationEvidence
        {
            RunningWindowTitle = "WhatsApp",
            InstalledAppName = "WhatsApp",
            WebUrl = "https://web.whatsapp.com",
        });

        destination.Kind.Should().Be(DestinationKind.App);
        destination.Source.Should().Be(DestinationSource.RunningWindow);
    }

    [Fact]
    public void Web_Table_Is_Only_The_Fallback_When_Nothing_Local_Matches()
    {
        var destination = DestinationResolver.Resolve("whatsapp", new DestinationEvidence
        {
            WebUrl = "https://web.whatsapp.com",
        });

        destination.Kind.Should().Be(DestinationKind.Url);
        destination.Source.Should().Be(DestinationSource.WebFallback);
        destination.Url.Should().Be("https://web.whatsapp.com");
    }

    [Fact]
    public void Explicit_Url_Wins_Over_Installed_App()
    {
        var destination = DestinationResolver.Resolve("https://web.whatsapp.com", new DestinationEvidence
        {
            InstalledAppName = "WhatsApp",
        });

        destination.Kind.Should().Be(DestinationKind.Url);
        destination.Source.Should().Be(DestinationSource.ExplicitUrl);
    }

    [Fact]
    public void Domain_Shorthand_Is_An_Explicit_Url()
    {
        DestinationResolver.TryExplicitUrl("github.com", out var url).Should().BeTrue();
        url.Should().Be("https://github.com/");
    }

    [Fact]
    public void Spoken_Browser_Intent_Beats_Installed_App()
    {
        var destination = DestinationResolver.Resolve("whatsapp", new DestinationEvidence
        {
            SpokenIntent = DestinationIntent.Browser,
            InstalledAppName = "WhatsApp",
            WebUrl = "https://web.whatsapp.com",
        });

        destination.Kind.Should().Be(DestinationKind.Url);
        destination.Source.Should().Be(DestinationSource.ExplicitIntent);
    }

    [Fact]
    public void Spoken_App_Intent_Never_Silently_Falls_Back_To_Web()
    {
        var destination = DestinationResolver.Resolve("whatsapp", new DestinationEvidence
        {
            SpokenIntent = DestinationIntent.App,
            WebUrl = "https://web.whatsapp.com",
        });

        destination.Kind.Should().Be(DestinationKind.Unresolved);
    }

    [Fact]
    public void Learned_App_Preference_Outranks_Web_And_Learned_Browser_Outranks_App()
    {
        var preferApp = DestinationResolver.Resolve("whatsapp", new DestinationEvidence
        {
            LearnedIntent = DestinationIntent.App,
            InstalledAppName = "WhatsApp",
            WebUrl = "https://web.whatsapp.com",
        });
        preferApp.Kind.Should().Be(DestinationKind.App);

        var preferWeb = DestinationResolver.Resolve("whatsapp", new DestinationEvidence
        {
            LearnedIntent = DestinationIntent.Browser,
            InstalledAppName = "WhatsApp",
            WebUrl = "https://web.whatsapp.com",
        });
        preferWeb.Kind.Should().Be(DestinationKind.Url);
        preferWeb.Source.Should().Be(DestinationSource.LearnedPreference);
    }

    [Fact]
    public void Learned_App_Preference_Does_Not_Fall_Back_To_Web_When_Uninstalled()
    {
        var destination = DestinationResolver.Resolve("whatsapp", new DestinationEvidence
        {
            LearnedIntent = DestinationIntent.App,
            WebUrl = "https://web.whatsapp.com",
        });

        destination.Kind.Should().Be(DestinationKind.Unresolved);
    }

    [Fact]
    public void Nothing_Matches_Resolves_Unresolved()
    {
        DestinationResolver.Resolve("qqzzxx-no-such-thing", new DestinationEvidence())
            .Kind.Should().Be(DestinationKind.Unresolved);
    }

    [Theory]
    [InlineData("whatsapp", "whatsapp", DestinationIntent.Any)]
    [InlineData("whatsapp in the browser", "whatsapp", DestinationIntent.Browser)]
    [InlineData("whatsapp on the web", "whatsapp", DestinationIntent.Browser)]
    [InlineData("whatsapp in my browser", "whatsapp", DestinationIntent.Browser)]
    [InlineData("the whatsapp app", "whatsapp", DestinationIntent.App)]
    [InlineData("whatsapp desktop", "whatsapp", DestinationIntent.App)]
    [InlineData("whatsapp desktop app", "whatsapp", DestinationIntent.App)]
    [InlineData("chrome to search for flights", "chrome to search for flights", DestinationIntent.Any)]
    public void ParseIntent_Splits_Target_From_Hint(string raw, string target, DestinationIntent intent)
    {
        DestinationResolver.TryParseIntent(raw, out var parsedTarget, out var parsedIntent).Should().Be(intent != DestinationIntent.Any);
        parsedTarget.Should().Be(target);
        parsedIntent.Should().Be(intent);
    }

    [Theory]
    [InlineData("no, the app", DestinationIntent.App)]
    [InlineData("No the app", DestinationIntent.App)]
    [InlineData("no, I meant the app", DestinationIntent.App)]
    [InlineData("open it in the app instead", DestinationIntent.App)]
    [InlineData("use the desktop app", DestinationIntent.App)]
    [InlineData("I meant the browser", DestinationIntent.Browser)]
    [InlineData("no, open the browser", DestinationIntent.Browser)]
    [InlineData("the web version", DestinationIntent.Browser)]
    [InlineData("no, that's the browser", DestinationIntent.Browser)]
    public void ParseCorrection_Recognizes_Cues(string text, DestinationIntent intent)
    {
        DestinationResolver.TryParseCorrection(text, out var parsed).Should().BeTrue();
        parsed.Should().Be(intent);
    }

    [Theory]
    [InlineData("open whatsapp")]
    [InlineData("open the app")]
    [InlineData("open the browser")]
    [InlineData("open notepad")]
    [InlineData("hello")]
    [InlineData("the weather")]
    [InlineData("no")]
    [InlineData("what is the app doing")]
    public void ParseCorrection_Ignores_Normal_Speech(string text)
    {
        DestinationResolver.TryParseCorrection(text, out _).Should().BeFalse();
    }

    [Fact]
    public void Router_Keeps_Open_Hint_As_Destination()
    {
        var browser = CommandRouter.Route("open whatsapp in the browser", hasGeminiKey: true);
        browser.Kind.Should().Be(RouteKind.Local);
        browser.Intent.Should().Be("open");
        browser.Target.Should().Be("whatsapp");
        browser.Destination.Should().Be(DestinationIntent.Browser);

        var app = CommandRouter.Route("open the whatsapp app", hasGeminiKey: true);
        app.Kind.Should().Be(RouteKind.Local);
        app.Target.Should().Be("whatsapp");
        app.Destination.Should().Be(DestinationIntent.App);

        var plain = CommandRouter.Route("open notepad", hasGeminiKey: true);
        plain.Destination.Should().Be(DestinationIntent.Any);

        var compound = CommandRouter.Route("open chrome to search for flights", hasGeminiKey: true);
        compound.Kind.Should().Be(RouteKind.Vision);
    }

    [Fact]
    public void Compiled_Plan_Preserves_Destination_Hint()
    {
        var plan = ActionPlanCompiler.FromDecisions(
            "u1",
            0,
            new[] { CommandRouter.Route("open whatsapp in the browser", hasGeminiKey: true) });

        plan.Steps.Should().HaveCount(1);
        plan.Steps[0].Action.Should().Be("open");
        plan.Steps[0].Target.Should().Be("whatsapp");
        plan.Steps[0].Destination.Should().Be(DestinationIntent.Browser);
    }

    // ---- S3.2 app index probes ----

    [Fact]
    public void AppIndex_HasMatch_Is_A_Side_Effect_Free_Probe()
    {
        var name = "Zebrafish Companion " + Guid.NewGuid().ToString("N");
        AppIndex.AddEntryForTest(name, "fake.exe");

        AppIndex.HasMatch(name, out var matched).Should().BeTrue();
        matched.Should().Be(name);
        AppIndex.HasMatch("zzzz-no-such-app-" + Guid.NewGuid().ToString("N"), out _).Should().BeFalse();
        AppIndex.HasMatch("https://example.com", out _).Should().BeFalse();
    }

    // ---- S3.3 adaptive endpoint ----

    [Theory]
    [InlineData("open whatsapp", 0, 450)]
    [InlineData("open whatsapp.", 0, 220)]
    [InlineData("is it open?", 0, 220)]
    [InlineData("open whatsapp,", 0, 650)]
    [InlineData("open whatsapp and", 0, 650)]
    [InlineData("open", 0, 450)]
    [InlineData("", 0, 450)]
    [InlineData("open whatsapp", 0.02, 400)]
    [InlineData("open whatsapp", 0.20, 550)]
    [InlineData("open whatsapp and", 0.20, 700)]
    public void EndpointPolicy_Adapts_To_Transcript_And_Noise(string partial, double noise, int expected)
    {
        EndpointPolicy.SilenceMs(partial, noise).Should().Be(expected);
    }

    [Theory]
    [InlineData("scroll down", 0, 300)]
    [InlineData("mute", 0, 300)]
    [InlineData("scroll down and", 0, 650)]   // continuation still wins
    [InlineData("scroll down,", 0, 650)]      // comma still wins
    [InlineData("scroll down.", 0, 220)]      // punctuation still wins
    [InlineData("scroll down", 0.20, 400)]    // noisy room
    [InlineData("scroll down", 0.02, 250)]    // quiet room
    public void EndpointPolicy_Shortens_Only_For_Complete_Commands(string partial, double noise, int expected)
    {
        EndpointPolicy.SilenceMs(partial, noise, completeCommand: true).Should().Be(expected);
    }

    // ---- S3.4 streaming WAV reader ----

    [Fact]
    public void WavReader_Emits_Pcm_Byte_By_Byte()
    {
        var pcm = new byte[240];
        for (var i = 0; i < pcm.Length; i++) pcm[i] = (byte)(i * 7);
        var wav = VoiceWav.FromPcm16(pcm);

        var reader = new WavPcmStreamReader();
        var output = new List<byte>();
        for (var i = 0; i < wav.Length; i++)
        {
            output.AddRange(reader.Feed(new[] { wav[i] }));
        }

        reader.SawDataChunk.Should().BeTrue();
        output.ToArray().Should().Equal(pcm);
    }

    [Fact]
    public void WavReader_Streams_First_Bytes_Before_Full_Response()
    {
        var pcm = new byte[480];
        for (var i = 0; i < pcm.Length; i++) pcm[i] = (byte)(i * 3);
        var wav = VoiceWav.FromPcm16(pcm);

        var reader = new WavPcmStreamReader();
        // Header + first 64 bytes of PCM already produce audio immediately.
        var first = reader.Feed(wav, 0, 44 + 64);
        first.Should().Equal(pcm.Take(64));
    }

    [Fact]
    public void WavReader_Skips_Odd_Sized_Chunks_With_Padding()
    {
        var pcm = new byte[] { 10, 20, 30, 40, 50, 60 };
        var wav = BuildWavWithJunk(pcm);

        var reader = new WavPcmStreamReader();
        var output = new List<byte>();
        foreach (var chunk in Split(wav, 5))
        {
            output.AddRange(reader.Feed(chunk));
        }

        output.ToArray().Should().Equal(pcm);
    }

    [Fact]
    public void WavReader_Treats_Zero_Size_Data_As_Stream_Until_Eof()
    {
        var header = BuildWavHeader(dataSize: 0);
        var pcm = new byte[] { 1, 2, 3, 4 };
        var reader = new WavPcmStreamReader();
        var output = new List<byte>();
        output.AddRange(reader.Feed(header));
        output.AddRange(reader.Feed(pcm));
        reader.SawDataChunk.Should().BeTrue();
        output.ToArray().Should().Equal(pcm);
    }

    [Fact]
    public void WavReader_Passes_Non_Wav_Through_Untouched()
    {
        var raw = Encoding.ASCII.GetBytes("this is not a wav file at all");
        var reader = new WavPcmStreamReader();
        var output = new List<byte>();
        foreach (var chunk in Split(raw, 4))
        {
            output.AddRange(reader.Feed(chunk));
        }

        output.ToArray().Should().Equal(raw);
    }

    // ---- S3.5 learned destination preferences ----

    [Fact]
    public void DestinationPreferences_RoundTrip_And_Normalize()
    {
        var path = Path.Combine(Path.GetTempPath(), "voxclick-prefs-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var prefs = new DestinationPreferences(path);
            prefs.Get("whatsapp").Should().Be(DestinationIntent.Any);

            prefs.Set("The WhatsApp App", DestinationIntent.App);
            prefs.Get("whatsapp").Should().Be(DestinationIntent.App);

            var reloaded = new DestinationPreferences(path);
            reloaded.Get("WhatsApp").Should().Be(DestinationIntent.App);

            reloaded.Set("whatsapp", DestinationIntent.Browser);
            reloaded.Get("whatsapp").Should().Be(DestinationIntent.Browser);

            reloaded.Clear("whatsapp").Should().BeTrue();
            reloaded.Get("whatsapp").Should().Be(DestinationIntent.Any);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void DestinationPreferences_Tolerate_Corrupt_File()
    {
        var path = Path.Combine(Path.GetTempPath(), "voxclick-prefs-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{not valid json");
            var prefs = new DestinationPreferences(path);
            prefs.Get("whatsapp").Should().Be(DestinationIntent.Any);
            prefs.Set("whatsapp", DestinationIntent.App);
            prefs.Get("whatsapp").Should().Be(DestinationIntent.App);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    private static byte[] BuildWavWithJunk(byte[] pcm)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        var riffSize = 4 + (8 + 16) + (8 + 4) + (8 + pcm.Length);
        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write(riffSize);
        w.Write(Encoding.ASCII.GetBytes("WAVE"));
        w.Write(Encoding.ASCII.GetBytes("fmt "));
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(24000);
        w.Write(48000);
        w.Write((short)2);
        w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("JUNK"));
        w.Write(3);
        w.Write(new byte[] { 1, 2, 3 });
        w.Write((byte)0);
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(pcm.Length);
        w.Write(pcm);
        w.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildWavHeader(int dataSize)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write(36 + dataSize);
        w.Write(Encoding.ASCII.GetBytes("WAVE"));
        w.Write(Encoding.ASCII.GetBytes("fmt "));
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(24000);
        w.Write(48000);
        w.Write((short)2);
        w.Write((short)16);
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(dataSize);
        w.Flush();
        return ms.ToArray();
    }

    private static IEnumerable<byte[]> Split(byte[] data, int size)
    {
        for (var i = 0; i < data.Length; i += size)
        {
            var chunk = new byte[Math.Min(size, data.Length - i)];
            Buffer.BlockCopy(data, i, chunk, 0, chunk.Length);
            yield return chunk;
        }
    }
}
