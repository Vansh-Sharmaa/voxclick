using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace VoxClick.Windows;

/// <summary>
/// Calls read-only brain operations (today, quality, tasks...) over the brain's
/// own local control channel. The brain writes <c>~/.voxclick/control-&lt;port&gt;.json</c>
/// with the control port and a random per-run token; every request must carry
/// that token. Nothing here can post input or lift a stop: the control channel
/// runs the same Session.call the CLI and MCP use.
/// </summary>
public static class BrainControl
{
    public sealed record Reply(bool Ok, JsonElement Value, string? Error)
    {
        public static Reply Fail(string error) => new(false, default, error);
    }

    public sealed record BrainIdentity(int Pid, string App);

    public static string ControlFilePath(int brainPort) =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".voxclick",
            $"control-{brainPort}.json");

    public static int PortOf(string? brainUrl)
    {
        if (!string.IsNullOrWhiteSpace(brainUrl)
            && Uri.TryCreate(BrainLaunch.SessionUrl(brainUrl), UriKind.Absolute, out var uri)
            && uri.Port > 0)
        {
            return uri.Port;
        }

        return ProviderCatalog.BrainPort;
    }

    /// <summary>The one-line request the control port expects: the token plus the op's arguments.</summary>
    public static string BuildRequest(string token, string op, object? args = null)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("token", token);
            writer.WriteString("op", op);
            if (args != null)
            {
                var extra = JsonSerializer.SerializeToElement(args);
                foreach (var property in extra.EnumerateObject())
                {
                    property.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    /// <summary>Ask the live control server who it is; null when no VoxClick brain answers.</summary>
    public static async Task<BrainIdentity?> PingAsync(string brainUrl, int timeoutMs = 2000)
    {
        var reply = await CallAsync(brainUrl, "ping", timeoutMs: timeoutMs);
        if (!reply.Ok || reply.Value.ValueKind != JsonValueKind.Object)
            return null;
        if (!reply.Value.TryGetProperty("app", out var app) || app.GetString() != "voxclick")
            return null;
        if (!reply.Value.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out var parsed) || parsed <= 0)
            return null;
        return new BrainIdentity(parsed, "voxclick");
    }

    /// <summary>Call one brain op; never throws: a failure is a Reply with Error set.</summary>
    public static async Task<Reply> CallAsync(string brainUrl, string op, object? args = null, int timeoutMs = 5000)
    {
        var path = ControlFilePath(PortOf(brainUrl));
        if (!File.Exists(path))
            return Reply.Fail("The brain is not running, so there is nothing to ask.");

        int port;
        string token;
        try
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            port = doc.RootElement.GetProperty("port").GetInt32();
            token = doc.RootElement.GetProperty("token").GetString() ?? "";
        }
        catch (Exception exc) when (exc is IOException or JsonException or KeyNotFoundException)
        {
            return Reply.Fail("The brain's control file could not be read: " + exc.Message);
        }

        try
        {
            using var client = new TcpClient();
            using var timeout = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync("127.0.0.1", port, timeout.Token);
            await using var stream = client.GetStream();
            var request = Encoding.UTF8.GetBytes(BuildRequest(token, op, args));
            await stream.WriteAsync(request, timeout.Token);
            await stream.FlushAsync(timeout.Token);

            var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            while (true)
            {
                var read = await stream.ReadAsync(chunk, timeout.Token);
                if (read <= 0) break;
                buffer.Write(chunk, 0, read);
                if (chunk[read - 1] == (byte)'\n') break;
            }

            using var reply = JsonDocument.Parse(buffer.ToArray());
            var root = reply.RootElement;
            if (root.TryGetProperty("error", out var error))
                return Reply.Fail(error.GetString() ?? "The brain refused the request.");
            if (root.TryGetProperty("offline", out _))
                return Reply.Fail("No app session is connected to the brain.");
            if (root.TryGetProperty("value", out var value))
                return new Reply(true, value.Clone(), null);
            return Reply.Fail("The brain sent no value.");
        }
        catch (OperationCanceledException)
        {
            return Reply.Fail($"The brain did not answer within {timeoutMs / 1000.0:0.#} s.");
        }
        catch (Exception exc) when (exc is IOException or SocketException or JsonException)
        {
            return Reply.Fail("Could not reach the brain: " + exc.Message);
        }
    }
}
