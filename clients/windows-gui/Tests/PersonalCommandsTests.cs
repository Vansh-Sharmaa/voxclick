using System;
using System.Collections.Generic;
using System.IO;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class PersonalCommandsTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public PersonalCommandsTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "voxclick-personal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "personal-commands.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static PersonalCommand WorkSetup(string id = "work") => new()
    {
        Id = id,
        Name = "Start work setup",
        Phrases = new List<string> { "start my work setup", "open my work stuff" },
        Steps = new List<PersonalCommandStep>
        {
            new() { Type = "open", Value = "brave" },
            new() { Type = "open", Value = "code" },
            new() { Type = "focus", Value = "code" },
        },
    };

    [Fact]
    public void Normalize_Lowercases_Strips_Punctuation_And_Collapses_Spaces()
    {
        PersonalCommandStore.Normalize("  Start My Work-Setup!! ").Should().Be("start my work setup");
        PersonalCommandStore.Normalize("Open   YouTube, please?").Should().Be("open youtube please");
        PersonalCommandStore.Normalize(null).Should().Be("");
        PersonalCommandStore.Normalize("   ").Should().Be("");
    }

    [Fact]
    public void TryMatch_Exact_Phrase_Is_Case_And_Punctuation_Insensitive()
    {
        var store = new PersonalCommandStore(_path);
        store.AddOrUpdate(WorkSetup()).Should().NotBeNull();

        store.TryMatch("Start my work setup!", out var match).Should().BeTrue();
        match.Id.Should().Be("work");
        match.Name.Should().Be("Start work setup");
    }

    [Fact]
    public void TryMatch_Allows_Filler_Words_Around_A_Phrase()
    {
        var store = new PersonalCommandStore(_path);
        store.AddOrUpdate(WorkSetup());

        store.TryMatch("please start my work setup", out var match).Should().BeTrue();
        match.Id.Should().Be("work");
        store.TryMatch("hey voxclick start my work setup", out _).Should().BeTrue();
    }

    [Fact]
    public void TryMatch_Tolerates_Small_Dictation_Typos_On_Long_Phrases()
    {
        var store = new PersonalCommandStore(_path);
        store.AddOrUpdate(WorkSetup());

        // One-character dictation slip on a long phrase still matches.
        store.TryMatch("start my work setap", out var match).Should().BeTrue();
        match.Id.Should().Be("work");
    }

    [Fact]
    public void TryMatch_Rejects_Unrelated_Phrases_And_Short_Fuzzy_Matches()
    {
        var store = new PersonalCommandStore(_path);
        store.AddOrUpdate(WorkSetup());
        store.AddOrUpdate(new PersonalCommand
        {
            Id = "hi",
            Name = "Hi",
            Phrases = new List<string> { "hi" },
            Steps = new List<PersonalCommandStep> { new() { Type = "say", Value = "Hello!" } },
        });

        store.TryMatch("open notepad", out _).Should().BeFalse();
        store.TryMatch("start the car", out _).Should().BeFalse();
        // Short phrases must match exactly; "hey" is not "hi".
        store.TryMatch("hey", out _).Should().BeFalse();
        store.TryMatch("hi", out var match).Should().BeTrue();
        match.Id.Should().Be("hi");
    }

    [Fact]
    public void TryMatch_Returns_False_On_Empty_Store_Or_Input()
    {
        var store = new PersonalCommandStore(_path);
        store.TryMatch("start my work setup", out _).Should().BeFalse();

        store.AddOrUpdate(WorkSetup());
        store.TryMatch("", out _).Should().BeFalse();
        store.TryMatch(null, out _).Should().BeFalse();
    }

    [Fact]
    public void AddOrUpdate_Persists_And_Reloads()
    {
        var store = new PersonalCommandStore(_path);
        var saved = store.AddOrUpdate(WorkSetup());
        saved.Should().NotBeNull();
        File.Exists(_path).Should().BeTrue();

        var reloaded = new PersonalCommandStore(_path);
        reloaded.Commands.Should().HaveCount(1);
        reloaded.Commands[0].Id.Should().Be("work");
        reloaded.Commands[0].Name.Should().Be("Start work setup");
        reloaded.Commands[0].Phrases.Should().Equal("start my work setup", "open my work stuff");
        reloaded.Commands[0].Steps.Should().HaveCount(3);
        reloaded.Commands[0].Steps[0].Type.Should().Be("open");
        reloaded.Commands[0].Steps[0].Value.Should().Be("brave");
        reloaded.TryMatch("open my work stuff", out var match).Should().BeTrue();
        match.Id.Should().Be("work");
    }

    [Fact]
    public void AddOrUpdate_Replaces_Existing_Command_And_Remove_Deletes()
    {
        var store = new PersonalCommandStore(_path);
        store.AddOrUpdate(WorkSetup());
        var updated = WorkSetup();
        updated.Name = "Morning setup";
        updated.Phrases = new List<string> { "good morning setup" };
        store.AddOrUpdate(updated);

        store.Commands.Should().HaveCount(1);
        store.Commands[0].Name.Should().Be("Morning setup");
        store.TryMatch("start my work setup", out _).Should().BeFalse();
        store.TryMatch("good morning setup", out _).Should().BeTrue();

        store.Remove("work").Should().BeTrue();
        store.Commands.Should().BeEmpty();
        new PersonalCommandStore(_path).Commands.Should().BeEmpty();
        store.Remove("work").Should().BeFalse();
    }

    [Fact]
    public void AddOrUpdate_Rejects_Invalid_Commands()
    {
        var store = new PersonalCommandStore(_path);

        store.AddOrUpdate(new PersonalCommand { Phrases = new List<string>(), Steps = new List<PersonalCommandStep> { new() { Type = "open", Value = "code" } } }).Should().BeNull();
        store.AddOrUpdate(new PersonalCommand { Phrases = new List<string> { "   " }, Steps = new List<PersonalCommandStep> { new() { Type = "open", Value = "code" } } }).Should().BeNull();
        store.AddOrUpdate(new PersonalCommand { Phrases = new List<string> { "do thing" }, Steps = new List<PersonalCommandStep>() }).Should().BeNull();
        store.AddOrUpdate(new PersonalCommand { Phrases = new List<string> { "do thing" }, Steps = new List<PersonalCommandStep> { new() { Type = "teleport", Value = "home" } } }).Should().BeNull();
        store.Commands.Should().BeEmpty();
    }

    [Fact]
    public void Sanitize_Dedupes_Phrases_And_Clamps_Waits_And_Defaults_Name()
    {
        var store = new PersonalCommandStore(_path);
        var saved = store.AddOrUpdate(new PersonalCommand
        {
            Name = "  ",
            Phrases = new List<string> { "do it", "DO IT!", " ", "do it now" },
            Steps = new List<PersonalCommandStep>
            {
                new() { Type = "wait", Value = "999999" },
                new() { Type = "OPEN", Value = "  notepad  " },
                new() { Type = "open", Value = "   " },
            },
        });

        saved.Should().NotBeNull();
        saved!.Name.Should().Be("do it");
        saved.Phrases.Should().Equal("do it", "do it now");
        saved.Steps.Should().HaveCount(2);
        saved.Steps[0].Type.Should().Be("wait");
        saved.Steps[0].Value.Should().Be(PersonalCommandStore.MaxWaitMs.ToString());
        saved.Steps[1].Type.Should().Be("open");
        saved.Steps[1].Value.Should().Be("notepad");
    }

    [Fact]
    public void ParseStepLine_Reads_All_Supported_Steps_And_Rejects_Unknown_Ones()
    {
        var open = PersonalCommandStore.ParseStepLine("open notepad");
        open.Should().NotBeNull();
        open!.Type.Should().Be("open");
        open.Value.Should().Be("notepad");

        var shell = PersonalCommandStore.ParseStepLine("shell Get-Date -Format yyyy-MM-dd");
        shell!.Type.Should().Be("shell");
        shell.Value.Should().Be("Get-Date -Format yyyy-MM-dd");

        var wait = PersonalCommandStore.ParseStepLine("wait 500");
        wait!.Type.Should().Be("wait");
        wait.Value.Should().Be("500");

        PersonalCommandStore.ParseStepLine("wait abc").Should().BeNull();
        PersonalCommandStore.ParseStepLine("wait -5").Should().BeNull();
        PersonalCommandStore.ParseStepLine("dance around").Should().BeNull();
        PersonalCommandStore.ParseStepLine("open").Should().BeNull();
        PersonalCommandStore.ParseStepLine("   ").Should().BeNull();
        PersonalCommandStore.ParseStepLine(null).Should().BeNull();

        PersonalCommandStore.FormatStep(open).Should().Be("open notepad");
    }

    [Fact]
    public void Corrupt_File_Loads_As_Empty_Instead_Of_Throwing()
    {
        File.WriteAllText(_path, "{ this is not valid json");
        var store = new PersonalCommandStore(_path);
        store.Commands.Should().BeEmpty();
    }

    [Fact]
    public void EditDistance_Works_For_Simple_Cases()
    {
        PersonalCommandStore.EditDistance("kitten", "sitting").Should().Be(3);
        PersonalCommandStore.EditDistance("same", "same").Should().Be(0);
        PersonalCommandStore.EditDistance("", "abc").Should().Be(3);
    }
}
