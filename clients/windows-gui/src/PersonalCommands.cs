using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Freefall.Windows;

/// <summary>One action inside a personal command.</summary>
public sealed class PersonalCommandStep
{
    /// <summary>open | shell | focus | key | type | say | wait</summary>
    public string Type { get; set; } = "open";
    public string Value { get; set; } = "";
}

/// <summary>A user-defined spoken phrase bound to one or more actions.</summary>
public sealed class PersonalCommand
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<string> Phrases { get; set; } = new();
    public List<PersonalCommandStep> Steps { get; set; } = new();
    /// <summary>Ask for confirmation before running (shell steps that look destructive always ask).</summary>
    public bool Confirm { get; set; }
}

/// <summary>
/// User-owned personal voice commands, stored as JSON in the VoxClick data
/// directory. A phrase like "start my work setup" can launch several apps or
/// run a script. Matching is local and deterministic (no model call), so a
/// personal command fires in well under 15 ms.
/// </summary>
public sealed class PersonalCommandStore
{
    public const int MaxCommands = 200;
    public const int MaxPhrasesPerCommand = 16;
    public const int MaxStepsPerCommand = 32;
    public const int MaxPhraseLength = 200;
    public const int MaxValueLength = 16 * 1024;
    public const int MaxWaitMs = 10_000;

    public static readonly string[] StepTypes = { "open", "shell", "focus", "key", "type", "say", "wait" };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _filePath;
    private readonly List<PersonalCommand> _commands = new();

    public PersonalCommandStore() : this(Path.Combine(AppPaths.DataDirectory, "personal-commands.json"))
    {
    }

    /// <summary>Explicit file path, so tests never touch the user's real commands.</summary>
    public PersonalCommandStore(string filePath)
    {
        _filePath = filePath;
        Load();
    }

    public string FilePath => _filePath;

    public IReadOnlyList<PersonalCommand> Commands => _commands;

    public void Reload()
    {
        _commands.Clear();
        Load();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            var json = File.ReadAllText(_filePath);
            var loaded = JsonSerializer.Deserialize<List<PersonalCommand>>(json, JsonOptions);
            if (loaded == null) return;
            foreach (var command in loaded)
            {
                var clean = Sanitize(command);
                if (clean != null && _commands.Count < MaxCommands)
                {
                    _commands.Add(clean);
                }
            }
        }
        catch
        {
            // A corrupt or unreadable file must never block startup; it starts empty.
        }
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(_commands, JsonOptions);
            var temp = _filePath + ".tmp";
            File.WriteAllText(temp, json, Encoding.UTF8);
            File.Move(temp, _filePath, overwrite: true);
        }
        catch
        {
            // Keep the in-memory list working even if the disk is read-only.
        }
    }

    /// <summary>Adds a new command or replaces an existing one with the same id.</summary>
    public PersonalCommand? AddOrUpdate(PersonalCommand? command)
    {
        var clean = Sanitize(command);
        if (clean == null) return null;

        var index = _commands.FindIndex(c => string.Equals(c.Id, clean.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            _commands[index] = clean;
        }
        else
        {
            if (_commands.Count >= MaxCommands) return null;
            _commands.Add(clean);
        }

        Save();
        return clean;
    }

    public bool Remove(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var removed = _commands.RemoveAll(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) Save();
        return removed;
    }

    /// <summary>
    /// Finds the personal command whose phrase best matches the spoken text.
    /// Exact (normalized) matches win; longer phrases also tolerate small
    /// dictation slips or extra filler words.
    /// </summary>
    public bool TryMatch(string? spoken, out PersonalCommand command)
    {
        command = null!;
        var norm = Normalize(spoken);
        if (norm.Length == 0) return false;

        PersonalCommand? best = null;
        var bestScore = 0.0;

        foreach (var candidate in _commands)
        {
            if (candidate.Phrases == null) continue;
            foreach (var phrase in candidate.Phrases)
            {
                var p = Normalize(phrase);
                if (p.Length == 0) continue;
                var score = MatchScore(norm, p);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = candidate;
                }
            }
        }

        if (best != null && bestScore >= 0.80)
        {
            command = best;
            return true;
        }

        return false;
    }

    private static double MatchScore(string spoken, string phrase)
    {
        if (string.Equals(spoken, phrase, StringComparison.Ordinal)) return 1.0;

        // Whole-phrase containment: tolerate up to two extra filler words
        // ("please start my work setup", "hey voxclick start my work setup").
        if (ContainsWords(spoken, phrase))
        {
            var extra = spoken.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length -
                        phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            return extra <= 2 ? 0.92 - extra * 0.02 : 0.0;
        }

        // Short phrases must match exactly; long ones tolerate small typos.
        if (phrase.Length < 6) return 0.0;

        var max = Math.Max(spoken.Length, phrase.Length);
        if (max == 0) return 0.0;
        var distance = EditDistance(spoken, phrase);
        var similarity = 1.0 - distance / (double)max;
        return similarity * 0.95;
    }

    private static bool ContainsWords(string haystack, string needle) =>
        (" " + haystack + " ").Contains(" " + needle + " ", StringComparison.Ordinal);

    /// <summary>Lowercases, turns punctuation into spaces, and collapses whitespace.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var ch in text.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                if (pendingSpace && sb.Length > 0) sb.Append(' ');
                pendingSpace = false;
                sb.Append(ch);
            }
            else
            {
                pendingSpace = true;
            }
        }
        return sb.ToString();
    }

    public static int EditDistance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;

        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(
                    Math.Min(current[j - 1] + 1, previous[j] + 1),
                    previous[j - 1] + cost);
            }
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }

    /// <summary>Parses one step line: "open notepad", "shell Get-Date", "wait 500", ...</summary>
    public static PersonalCommandStep? ParseStepLine(string? raw)
    {
        var line = (raw ?? string.Empty).Trim();
        if (line.Length == 0) return null;

        var split = line.IndexOfAny(new[] { ' ', '\t' });
        var type = (split < 0 ? line : line.Substring(0, split)).Trim().ToLowerInvariant();
        var value = split < 0 ? string.Empty : line.Substring(split + 1).Trim();
        if (!StepTypes.Contains(type)) return null;

        if (type == "wait")
        {
            if (!int.TryParse(value, out var ms) || ms < 0) return null;
            value = Math.Min(ms, MaxWaitMs).ToString();
        }
        else if (value.Length == 0)
        {
            return null;
        }

        return new PersonalCommandStep { Type = type, Value = value };
    }

    public static string FormatStep(PersonalCommandStep step) =>
        string.IsNullOrWhiteSpace(step.Value) ? step.Type : $"{step.Type} {step.Value}";

    private static PersonalCommand? Sanitize(PersonalCommand? command)
    {
        if (command == null) return null;

        var phrases = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var phrase in command.Phrases ?? new List<string>())
        {
            var clean = (phrase ?? string.Empty).Trim();
            if (clean.Length == 0 || clean.Length > MaxPhraseLength) continue;
            var key = Normalize(clean);
            if (key.Length == 0 || !seen.Add(key)) continue;
            phrases.Add(clean);
            if (phrases.Count >= MaxPhrasesPerCommand) break;
        }
        if (phrases.Count == 0) return null;

        var steps = new List<PersonalCommandStep>();
        foreach (var step in command.Steps ?? new List<PersonalCommandStep>())
        {
            if (step == null) continue;
            var type = (step.Type ?? string.Empty).Trim().ToLowerInvariant();
            if (!StepTypes.Contains(type)) continue;
            var value = (step.Value ?? string.Empty).Trim();
            if (type == "wait")
            {
                if (!int.TryParse(value, out var ms) || ms < 0) continue;
                value = Math.Min(ms, MaxWaitMs).ToString();
            }
            else if (value.Length == 0)
            {
                continue;
            }
            if (value.Length > MaxValueLength) value = value.Substring(0, MaxValueLength);
            steps.Add(new PersonalCommandStep { Type = type, Value = value });
            if (steps.Count >= MaxStepsPerCommand) break;
        }
        if (steps.Count == 0) return null;

        var name = (command.Name ?? string.Empty).Trim();
        if (name.Length == 0) name = phrases[0];
        if (name.Length > MaxPhraseLength) name = name.Substring(0, MaxPhraseLength);

        return new PersonalCommand
        {
            Id = string.IsNullOrWhiteSpace(command.Id) ? Guid.NewGuid().ToString("N") : command.Id.Trim(),
            Name = name,
            Phrases = phrases,
            Steps = steps,
            Confirm = command.Confirm,
        };
    }
}
