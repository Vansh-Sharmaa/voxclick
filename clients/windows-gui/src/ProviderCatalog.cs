using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace VoxClick.Windows;

/// <summary>
/// The one provider table: <c>src/freefall/providers.json</c>, shared with the
/// brain. Model defaults, base URLs and key names are data, not code, so a
/// model rename is a data change instead of synchronized edits in C# and
/// Python (the two tables had already drifted).
///
/// Lookup order: <c>FREEFALL_PROVIDERS_JSON</c>, then <c>providers.json</c>
/// next to the executable (copied at build), then <c>FREEFALL_HOME</c>, then
/// the nearest <c>src/freefall/providers.json</c> walking up from the
/// executable (dev checkouts).
/// </summary>
public static class ProviderCatalog
{
    public sealed class Entry
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public string Vendor { get; init; } = "";
        public IReadOnlyList<string> Aliases { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> KeyEnvs { get; init; } = Array.Empty<string>();
        public string BaseUrl { get; init; } = "";
        public string DefaultModel { get; init; } = "";
        public IReadOnlyList<string> ModelSuggestions { get; init; } = Array.Empty<string>();
        public bool Local { get; init; }

        public string? KeyAccount => KeyEnvs.Count > 0 ? KeyEnvs[0] : null;
    }

    public sealed class Snapshot
    {
        public int BrainPort { get; init; } = 8765;
        public string DiscoveryFile { get; init; } = "brain.json";
        public string SessionPath { get; init; } = "/v1/session";
        public string DefaultProvider { get; init; } = "";
        public string DefaultDecider { get; init; } = "";
        public string DefaultStt { get; init; } = "";
        public string DefaultLiveProvider { get; init; } = "";
        public string DefaultGrounder { get; init; } = "";
        public IReadOnlyList<Entry> Providers { get; init; } = Array.Empty<Entry>();
        public string? SourcePath { get; init; }
        public string? LoadError { get; init; }

        public string BrainUrl => $"ws://127.0.0.1:{BrainPort}{SessionPath}";

        public Entry? Find(string? name)
        {
            var key = (name ?? "").Trim().ToLowerInvariant();
            if (key.Length == 0) return null;
            // Exact id/vendor/name first, then aliases, so a provider's own
            // id always wins over another provider's alias.
            foreach (var field in new Func<Entry, IEnumerable<string>>[]
                     { e => new[] { e.Id }, e => new[] { e.Vendor }, e => new[] { e.Name }, e => e.Aliases })
            {
                var hit = Providers.FirstOrDefault(e => field(e).Any(v => v.Equals(key, StringComparison.OrdinalIgnoreCase)));
                if (hit != null) return hit;
            }
            return null;
        }
    }

    private static readonly Lazy<Snapshot> Loaded = new(Load, isThreadSafe: true);

    public static Snapshot Current => Loaded.Value;
    public static int BrainPort => Current.BrainPort;
    public static string BrainUrl => Current.BrainUrl;
    public static Entry? Find(string? name) => Current.Find(name);

    public static IEnumerable<string> CandidatePaths()
    {
        var env = Environment.GetEnvironmentVariable("FREEFALL_PROVIDERS_JSON");
        if (!string.IsNullOrWhiteSpace(env)) yield return env;
        var baseDir = AppContext.BaseDirectory;
        yield return Path.Combine(baseDir, "providers.json");
        var home = Environment.GetEnvironmentVariable("FREEFALL_HOME");
        if (!string.IsNullOrWhiteSpace(home)) yield return Path.Combine(home, "src", "voxclick", "providers.json");
        var dir = new DirectoryInfo(baseDir);
        for (var i = 0; i < 10 && dir != null; i++, dir = dir.Parent)
            yield return Path.Combine(dir.FullName, "src", "voxclick", "providers.json");
    }

    private static Snapshot Load()
    {
        var path = CandidatePaths().FirstOrDefault(File.Exists);
        if (path == null)
            return new Snapshot { LoadError = "providers.json not found (looked in: " + string.Join("; ", CandidatePaths()) + ")" };
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            JsonElement defaults = default;
            if (root.TryGetProperty("defaults", out var d)) defaults = d;
            string Get(JsonElement obj, string name) =>
                obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString() ?? ""
                    : "";
            string[] Strings(JsonElement obj, string name) =>
                obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
                    ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").ToArray()
                    : Array.Empty<string>();

            var port = 8765;
            var discovery = "brain.json";
            var sessionPath = "/v1/session";
            if (root.TryGetProperty("brain_port", out var bp))
            {
                if (bp.TryGetProperty("default", out var p) && p.TryGetInt32(out var pv)) port = pv;
                var df = Get(bp, "discovery_file");
                if (df.Length > 0) discovery = df;
                var sp = Get(bp, "session_path");
                if (sp.Length > 0) sessionPath = sp;
            }

            var providers = new List<Entry>();
            if (root.TryGetProperty("providers", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    providers.Add(new Entry
                    {
                        Id = Get(item, "id"),
                        Name = Get(item, "name"),
                        Vendor = Get(item, "vendor"),
                        Aliases = Strings(item, "aliases"),
                        KeyEnvs = Strings(item, "key_envs"),
                        BaseUrl = Get(item, "base_url"),
                        DefaultModel = Get(item, "default_model"),
                        ModelSuggestions = Strings(item, "model_suggestions"),
                        Local = item.TryGetProperty("local", out var local) && local.ValueKind == JsonValueKind.True,
                    });
                }
            }

            return new Snapshot
            {
                BrainPort = port,
                DiscoveryFile = discovery,
                SessionPath = sessionPath,
                DefaultProvider = Get(defaults, "provider"),
                DefaultDecider = Get(defaults, "decider"),
                DefaultStt = Get(defaults, "stt"),
                DefaultLiveProvider = Get(defaults, "live_provider"),
                DefaultGrounder = Get(defaults, "grounder"),
                Providers = providers,
                SourcePath = path,
            };
        }
        catch (Exception exc) when (exc is IOException or JsonException or UnauthorizedAccessException)
        {
            return new Snapshot { LoadError = $"providers.json at {path} could not be read: {exc.Message}" };
        }
    }
}
