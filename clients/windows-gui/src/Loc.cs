using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace VoxClick.Windows;

/// <summary>
/// User-interface text from one map, with English as the built-in fallback.
///
/// Keys are ascii identifiers (<c>confirm.allow</c>); the English value lives
/// in <see cref="English"/> and any other language is a JSON file under
/// Assets/Loc/<c>culture</c>.json shaped <c>{"confirm.allow": "Zulassen"}</c>.
/// A missing key or an unreadable file returns English, never an empty
/// string, so an unpackaged build without translations still reads correctly.
/// </summary>
public static class Loc
{
    public static readonly IReadOnlyDictionary<string, string> English =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["confirm.title"] = "VoxClick needs your permission",
            ["confirm.caption"] = "Permission needed",
            ["confirm.wants"] = "VoxClick wants to:",
            ["confirm.hint"] = "Say yes or no, or use a button. Silence cancels it.",
            ["confirm.allow"] = "Allow",
            ["confirm.deny"] = "Deny",

            ["today.title"] = "VoxClick Today",
            ["today.heading"] = "Today",
            ["today.subtitle"] =
                "Due reminders and tasks, open commitments, unfinished runs and recent turns. Read-only.",
            ["today.refresh"] = "Refresh",
            ["today.loading"] = "Loading...",
            ["today.asking"] = "Asking the brain...",
            ["today.noBrain"] = "The brain did not answer.",
            ["today.nothingDue"] = "Nothing scheduled.",
            ["today.noCommitments"] = "No open commitments.",
            ["today.noRecovery"] = "No unfinished runs.",
            ["today.noTurns"] = "No turns recorded yet.",
            // {0} is the local time of the snapshot.
            ["today.asOf"] = "As of {0}.",
            ["onboarding.welcome"] = "Welcome",
            ["onboarding.permissions"] = "Permissions",
            ["onboarding.models"] = "Models",
            ["onboarding.voice"] = "Voice",
            ["onboarding.shortcuts"] = "Shortcuts",
            ["onboarding.disclosure"] = "Disclosure",
            ["onboarding.done"] = "Done",
        };

    private static Dictionary<string, string>? _active;
    private static string _culture = "";

    /// <summary>The locale the UI is showing; empty means English.</summary>
    public static string Culture => _culture;

    public static string Get(string key)
    {
        if (_active is not null && _active.TryGetValue(key, out var value) && value.Length > 0)
        {
            return value;
        }

        return English.TryGetValue(key, out var english) ? english : key;
    }

    public static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>
    /// Loads <paramref name="culture"/>'s map (e.g. <c>de</c>). Unknown or
    /// empty culture falls back to English. Returns the culture now in use.
    /// </summary>
    public static string Use(string culture)
    {
        _active = null;
        _culture = "";
        if (string.IsNullOrWhiteSpace(culture))
        {
            return _culture;
        }

        var path = MapPath(culture);
        try
        {
            if (path is not null && File.Exists(path))
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
                if (parsed is { Count: > 0 })
                {
                    _active = new Dictionary<string, string>(parsed, StringComparer.Ordinal);
                    _culture = culture;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A broken translation must never break the window.
            _active = null;
            _culture = "";
        }

        return _culture;
    }

    /// <summary>Where a language's map is looked up next to the executable.</summary>
    public static string? MapPath(string culture)
    {
        if (!IsLanguageTag(culture))
        {
            return null;
        }

        return Path.Combine(AppContext.BaseDirectory, "Assets", "Loc", culture + ".json");
    }

    /// <summary>
    /// True for a bare language tag (<c>de</c>, <c>pt-BR</c>): ascii letters,
    /// an optional dash and region. The tag becomes a file name, so anything
    /// with a separator, a dot or a colon is refused before it is joined.
    /// </summary>
    public static bool IsLanguageTag(string culture)
    {
        if (string.IsNullOrEmpty(culture) || culture.Length > 16)
        {
            return false;
        }

        foreach (var part in culture.Split('-'))
        {
            if (part.Length is < 2 or > 8)
            {
                return false;
            }

            foreach (var c in part)
            {
                if (!char.IsAsciiLetter(c))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
