using System;
using System.IO;
using FluentAssertions;
using VoxClick.Windows;
using Xunit;

namespace VoxClick.Windows.Tests;

public class LocTests
{
    [Fact]
    public void Every_english_string_and_key_is_present()
    {
        Loc.English.Should().NotBeEmpty();
        foreach (var (key, value) in Loc.English)
        {
            key.Should().MatchRegex("^[a-z]+(\\.[A-Za-z]+)+$");
            value.Should().NotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void Unknown_key_returns_the_key_and_known_key_returns_english()
    {
        Loc.Use("");
        Loc.Get("confirm.allow").Should().Be("Allow");
        Loc.Get("no.such.key").Should().Be("no.such.key");
    }

    [Fact]
    public void Format_fills_the_argument()
    {
        Loc.Use("");
        Loc.Format("today.asOf", "9:41 AM").Should().Be("As of 9:41 AM.");
    }

    [Fact]
    public void A_language_map_overrides_english_and_missing_keys_fall_back()
    {
        var path = Loc.MapPath("qq")!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{\"confirm.allow\": \"Quietly\"}");
        try
        {
            Loc.Use("qq").Should().Be("qq");
            Loc.Get("confirm.allow").Should().Be("Quietly");
            Loc.Get("confirm.deny").Should().Be("Deny");
        }
        finally
        {
            File.Delete(path);
            Loc.Use("");
        }

        Loc.Culture.Should().BeEmpty();
        Loc.Get("confirm.allow").Should().Be("Allow");
    }

    [Fact]
    public void An_unknown_language_or_broken_file_stays_english()
    {
        Loc.Use("zz").Should().BeEmpty();
        Loc.Get("today.heading").Should().Be("Today");

        var path = Loc.MapPath("qq")!;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ not json");
        try
        {
            Loc.Use("qq").Should().BeEmpty();
            Loc.Get("today.heading").Should().Be("Today");
        }
        finally
        {
            File.Delete(path);
            Loc.Use("");
        }
    }

    [Fact]
    public void Regional_tag_falls_back_to_the_base_language_map()
    {
        try
        {
            Loc.Use("hi-IN").Should().Be("hi");
            Loc.Get("confirm.allow").Should().Be("अनुमति दें");
            Loc.Use("de-DE").Should().Be("de");
            Loc.Get("confirm.allow").Should().Be("Erlauben");
            Loc.Use("en-US").Should().Be("en");
            Loc.Get("confirm.allow").Should().Be("Allow");
        }
        finally
        {
            Loc.Use("");
        }
    }

    [Fact]
    public void English_hindi_and_german_maps_are_shipped_and_complete()
    {
        var root = BrainRuntime.FindSourceRoot(AppContext.BaseDirectory);
        root.Should().NotBeNull("the test project builds under the checkout");
        var loc = Path.Combine(root!, "clients", "windows-gui", "Assets", "Loc");
        foreach (var culture in new[] { "en", "hi", "de" })
        {
            File.Exists(Path.Combine(loc, culture + ".json")).Should().BeTrue($"{culture}.json must ship");
            Loc.Use(culture).Should().Be(culture);
            Loc.Get("onboarding.welcomeHeadline").Should().NotBeNullOrWhiteSpace();
        }

        Loc.Use("hi");
        Loc.Get("settings.navConnection").Should().NotBe(Loc.English["settings.navConnection"]);
        Loc.Use("");
    }

    [Fact]
    public void Every_shipped_language_file_has_exactly_the_english_keys()
    {
        var root = BrainRuntime.FindSourceRoot(AppContext.BaseDirectory);
        root.Should().NotBeNull("the test project builds under the checkout");
        var loc = Path.Combine(root!, "clients", "windows-gui", "Assets", "Loc");
        Directory.Exists(loc).Should().BeTrue();

        foreach (var file in Directory.GetFiles(loc, "*.json"))
        {
            var culture = Path.GetFileNameWithoutExtension(file);
            Loc.IsLanguageTag(culture).Should().BeTrue($"{culture} must be a language tag");

            var map = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.Dictionary<string, string>>(
                File.ReadAllText(file))!;
            map.Keys.Should().BeEquivalentTo(Loc.English.Keys, $"{culture}.json must match the English key set");
            foreach (var (key, value) in map)
            {
                value.Should().NotBeNullOrWhiteSpace($"{culture}:{key}");
            }
        }
    }

    [Theory]
    [InlineData("de", true)]
    [InlineData("pt-BR", true)]
    [InlineData("", false)]
    [InlineData("../etc", false)]
    [InlineData("de.json", false)]
    [InlineData("C:x", false)]
    [InlineData("de-DE-x-private", true)]
    [InlineData("verylonglanguagetag", false)]
    public void Only_bare_language_tags_become_file_names(string culture, bool ok)
    {
        Loc.IsLanguageTag(culture).Should().Be(ok);
    }
}
