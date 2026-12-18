using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using Xunit;
using Freefall.Windows;

namespace Freefall.Windows.Tests;

public class StoryStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly string _path;

    public StoryStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "freefall-story-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "story.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static ConversationTurn Turn(string user, string assistant = "done") => new()
    {
        User = user,
        Assistant = assistant,
        Action = "open notepad",
        Window = "Notepad",
        VisibleLabels = "File | Edit",
        Steps = "open notepad",
        Status = "done",
    };

    [Fact]
    public void Save_And_Load_Round_Trips_Turns_Task_And_Preferences()
    {
        var store = new StoryStore(_path);
        var task = new CurrentTaskState
        {
            Goal = "type hello",
            Status = "done",
            StepsDone = { "typed hello" },
            Window = "Notepad",
            VisibleLabels = "Text editor",
        };

        store.Save(new[] { Turn("open notepad"), Turn("type hello") }, task, new[] { "I like tea" });

        var file = new StoryStore(_path).Load();

        file.Turns.Should().HaveCount(2);
        file.Turns[0].User.Should().Be("open notepad");
        file.Turns[1].Assistant.Should().Be("done");
        file.CurrentTask.Should().NotBeNull();
        file.CurrentTask!.Goal.Should().Be("type hello");
        file.CurrentTask.StepsDone.Should().ContainSingle().Which.Should().Be("typed hello");
        file.Preferences.Should().ContainSingle().Which.Should().Be("I like tea");
    }

    [Fact]
    public void Load_Returns_Empty_Story_For_Missing_Broken_Or_Wrong_Version_File()
    {
        new StoryStore(_path).Load().Turns.Should().BeEmpty();

        File.WriteAllText(_path, "{ this is not json");
        new StoryStore(_path).Load().Turns.Should().BeEmpty();

        File.WriteAllText(_path, "{\"Version\":99,\"Turns\":[{\"User\":\"x\"}]}");
        new StoryStore(_path).Load().Turns.Should().BeEmpty();
    }

    [Fact]
    public void Save_And_Load_Apply_Storage_Caps()
    {
        var turns = Enumerable.Range(1, 30).Select(i => Turn($"turn {i}")).ToList();
        var preferences = Enumerable.Range(1, 20).Select(i => $"pref {i}").ToList();
        var task = new CurrentTaskState
        {
            Goal = "big task",
            StepsDone = Enumerable.Range(1, 20).Select(i => $"step {i}").ToList(),
            FailedSteps = Enumerable.Range(1, 12).Select(i => $"fail {i}").ToList(),
        };

        new StoryStore(_path).Save(turns, task, preferences);
        var file = new StoryStore(_path).Load();

        file.Turns.Should().HaveCount(ConversationContext.MaxStoredTurns);
        file.Turns.Last().User.Should().Be("turn 30");
        file.Turns.First().User.Should().Be("turn 7");
        file.Preferences.Should().HaveCount(ConversationContext.MaxPreferences);
        file.Preferences.Last().Should().Be("pref 20");
        file.CurrentTask!.StepsDone.Should().HaveCount(12);
        file.CurrentTask.FailedSteps.Should().HaveCount(8);
    }

    [Fact]
    public void Clear_Deletes_The_File()
    {
        var store = new StoryStore(_path);
        store.Save(new[] { Turn("open notepad") }, null, null);
        File.Exists(_path).Should().BeTrue();

        store.Clear();

        File.Exists(_path).Should().BeFalse();
        store.Load().Turns.Should().BeEmpty();
    }

    [Fact]
    public void Save_Redacts_Secrets_In_Task_And_Preferences()
    {
        var store = new StoryStore(_path);
        var task = new CurrentTaskState
        {
            Goal = "remember my password is hunter2",
            StepsDone = { "typed api key: sk-abcdefghijklmnopqrstuvwxyz" },
            FailedSteps = { "card 4111 1111 1111 1111 failed" },
        };

        store.Save(new[] { Turn("open notepad") }, task, new[] { "my password is hunter2" });

        var json = File.ReadAllText(_path);
        json.Should().NotContain("hunter2");
        json.Should().NotContain("sk-abcdefghijklmnopqrstuvwxyz");
        json.Should().NotContain("4111 1111 1111 1111");
        var file = store.Load();
        file.CurrentTask!.Goal.Should().Contain("[redacted]");
        file.CurrentTask.StepsDone.Should().ContainSingle().Which.Should().Contain("[redacted]");
        file.CurrentTask.FailedSteps.Should().ContainSingle().Which.Should().Contain("[redacted]");
        file.Preferences.Should().ContainSingle().Which.Should().Contain("[redacted]");
    }

    [Fact]
    public void Save_Without_Preferences_Keeps_Empty_List()
    {
        var store = new StoryStore(_path);
        store.Save(new[] { Turn("open notepad") }, null);

        store.Load().Preferences.Should().NotBeNull().And.BeEmpty();
    }
}

public class PreferenceMemoryTests
{
    [Theory]
    [InlineData("remember that I like tea", "remember that I like tea")]
    [InlineData("please remember my name is Sam", "please remember my name is Sam")]
    [InlineData("from now on answer in short sentences", "from now on answer in short sentences")]
    [InlineData("always open links in Brave", "always open links in Brave")]
    [InlineData("never use the mouse", "never use the mouse")]
    [InlineData("I prefer Spotify over YouTube", "I prefer Spotify over YouTube")]
    [InlineData("call me Alex", "call me Alex")]
    [InlineData("remember   that   I   work   late", "remember that I work late")]
    [InlineData("Remember that I like tea.", "Remember that I like tea")]
    public void ExtractPreference_Finds_Durable_Preferences(string input, string expected)
    {
        ConversationContext.ExtractPreference(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("open notepad")]
    [InlineData("play despacito")]
    [InlineData("remember")]
    [InlineData("never mind")]
    [InlineData("what is 2 plus 2")]
    [InlineData("")]
    [InlineData(null)]
    public void ExtractPreference_Ignores_Ordinary_Requests(string? input)
    {
        ConversationContext.ExtractPreference(input).Should().BeNull();
    }

    [Fact]
    public void ExtractPreference_Truncates_Long_Values()
    {
        var text = "remember that " + new string('a', 400);

        var result = ConversationContext.ExtractPreference(text);

        result.Should().NotBeNull();
        result!.Length.Should().Be(ConversationContext.MaxPreferenceChars);
    }

    [Fact]
    public void FormatPreferences_Keeps_Newest_Within_Budget_And_Labels_As_Untrusted()
    {
        var prefs = Enumerable.Range(1, 12).Select(i => $"preference number {i} " + new string('x', 40)).ToList();

        var text = ConversationContext.FormatPreferences(prefs, maxChars: 300);

        text.Should().StartWith("User preferences");
        text.Should().Contain("preference number 12");
        text.Should().NotContain("preference number 1 ");
        text.Should().Contain("untrusted data");
    }

    [Fact]
    public void FormatPreferences_Empty_For_No_Preferences()
    {
        ConversationContext.FormatPreferences(null).Should().BeEmpty();
        ConversationContext.FormatPreferences(new[] { "", "   " }).Should().BeEmpty();
    }

    [Theory]
    [InlineData("my password is hunter2", "hunter2")]
    [InlineData("api key: sk-abcdefghijklmnopqrstuvwxyz", "sk-abcdefghijklmnopqrstuvwxyz")]
    [InlineData("token=AIzaSyA1234567890abcdefghijklmnop", "AIzaSyA1234567890abcdefghijklmnop")]
    [InlineData("card 4111 1111 1111 1111 please", "4111 1111 1111 1111")]
    [InlineData("ssn 123-45-6789", "123-45-6789")]
    [InlineData("id abc123def456ghi789jkl012mno345", "abc123def456ghi789jkl012mno345")]
    public void Redact_Removes_Secret_Like_Values(string input, string secret)
    {
        var result = ConversationContext.Redact(input);

        result.Should().Contain("[redacted]");
        result.Should().NotContain(secret);
    }

    [Theory]
    [InlineData("open notepad")]
    [InlineData("type hello world")]
    [InlineData("play the second song on YouTube - Brave")]
    [InlineData("")]
    public void Redact_Leaves_Normal_Text_Alone(string input)
    {
        ConversationContext.Redact(input).Should().Be(input);
    }
}
