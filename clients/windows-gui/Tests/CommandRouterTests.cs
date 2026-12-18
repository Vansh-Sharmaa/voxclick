using FluentAssertions;
using Xunit;
using Freefall.Windows;

namespace Freefall.Windows.Tests;

public class CommandRouterTests
{
    private static RouteDecision Route(string text, bool key = true, bool personal = false) =>
        CommandRouter.Route(text, key, personal ? (_ => true) : null);

    [Theory]
    [InlineData("stop", "stop")]
    [InlineData("cancel", "stop")]
    [InlineData("stop everything", "stop")]
    [InlineData("show numbers", "show_numbers")]
    [InlineData("hide numbers", "hide_numbers")]
    [InlineData("clear region", "clear_region")]
    [InlineData("click here", "click_here")]
    [InlineData("read screen", "read_screen")]
    [InlineData("read window text", "read_screen")]
    public void Builtins_Are_Local(string input, string intent)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be(intent);
    }

    [Fact]
    public void Personal_Command_Routes_Local_Before_Generic_Open()
    {
        var decision = Route("start my work setup", personal: true);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("personal");

        // The same phrase without a personal binding is a simple open, still local.
        var plain = Route("start my work setup", personal: false);
        plain.Kind.Should().Be(RouteKind.Local);
        plain.Intent.Should().Be("open");
    }

    [Theory]
    [InlineData("scroll up", "up")]
    [InlineData("scroll down", "down")]
    [InlineData("scroll down 3", "down 3")]
    [InlineData("scroll up 10", "up 10")]
    public void Scroll_Routes_Local_With_Target(string input, string target)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("scroll");
        decision.Target.Should().Be(target);
    }

    [Theory]
    [InlineData("press enter", "enter")]
    [InlineData("press ctrl+t", "ctrl+t")]
    [InlineData("hit alt+tab", "alt+tab")]
    [InlineData("tap f5", "f5")]
    [InlineData("key ctrl+s", "ctrl+s")]
    public void Press_Valid_Key_Combo_Routes_Local(string input, string key)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("press");
        decision.Target.Should().Be(key);
    }

    [Fact]
    public void Press_Unknown_Key_Falls_Through_To_Vision()
    {
        var decision = Route("press flurble");
        decision.Kind.Should().Be(RouteKind.Vision);
        decision.Intent.Should().Be("task");
    }

    [Fact]
    public void Type_Routes_Local_Only_For_Simple_Payloads()
    {
        var simple = Route("type hello world");
        simple.Kind.Should().Be(RouteKind.Local);
        simple.Intent.Should().Be("type");
        simple.Target.Should().Be("hello world");

        var quoted = Route("type \"hello world\"");
        quoted.Intent.Should().Be("type");
        quoted.Target.Should().Be("hello world");

        // Filling a form is a multi-step UI task: keep it for vision.
        var compound = Route("type hello into the search box");
        compound.Kind.Should().Be(RouteKind.Vision);
        compound.Intent.Should().Be("task");
    }

    [Fact]
    public void Focus_Routes_Local_For_A_Single_Window()
    {
        var decision = Route("focus chrome");
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("focus");
        decision.Target.Should().Be("chrome");

        Route("focus chrome and click save").Kind.Should().Be(RouteKind.Vision);
    }

    [Fact]
    public void Click_Routes_Local_For_A_Single_Control()
    {
        var decision = Route("click save");
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("click");
        decision.Target.Should().Be("save");

        var numbered = Route("click 3");
        numbered.Intent.Should().Be("click");
        numbered.Target.Should().Be("3");

        Route("click save and close the window").Kind.Should().Be(RouteKind.Vision);
    }

    [Fact]
    public void Open_Routes_Local_Only_For_Simple_Targets()
    {
        var app = Route("open notepad");
        app.Kind.Should().Be(RouteKind.Local);
        app.Intent.Should().Be("open");
        app.Target.Should().Be("notepad");

        Route("launch code").Intent.Should().Be("open");
        Route("start calculator").Target.Should().Be("calculator");

        // Compound requests are multi-step UI tasks and stay with the vision model.
        var compound = Route("open YouTube and play ASAP Rocky");
        compound.Kind.Should().Be(RouteKind.Vision);
        compound.Intent.Should().Be("task");

        Route("open notepad and type hello").Kind.Should().Be(RouteKind.Vision);
        Route("open chrome to search for flights").Kind.Should().Be(RouteKind.Vision);
    }

    [Theory]
    [InlineData("what do you see right now")]
    [InlineData("what's on my screen?")]
    [InlineData("describe the screen")]
    [InlineData("what is this")]
    [InlineData("what is the capital of France")]
    public void Screen_Questions_Use_Vision(string input)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Vision);
        decision.Intent.Should().Be("screen_question");
    }

    [Fact]
    public void Ambiguous_Task_Uses_Vision_When_Key_Exists_Else_Engine()
    {
        var withKey = Route("organize my downloads folder into subfolders", key: true);
        withKey.Kind.Should().Be(RouteKind.Vision);
        withKey.Intent.Should().Be("task");

        var withoutKey = Route("organize my downloads folder into subfolders", key: false);
        withoutKey.Kind.Should().Be(RouteKind.Engine);
        withoutKey.Intent.Should().Be("engine");
    }

    [Fact]
    public void Empty_Input_Is_Not_Routed_To_Vision()
    {
        var decision = CommandRouter.Route("   ", true);
        decision.Kind.Should().Be(RouteKind.Engine);
        decision.Intent.Should().Be("empty");
    }

    [Fact]
    public void IsCompound_Detects_Multi_Step_Requests()
    {
        CommandRouter.IsCompound("youtube and play ASAP Rocky").Should().BeTrue();
        CommandRouter.IsCompound("notepad then save").Should().BeTrue();
        CommandRouter.IsCompound("notepad").Should().BeFalse();
        CommandRouter.IsCompound("").Should().BeFalse();
    }

    [Theory]
    [InlineData("play", "media_play_pause")]
    [InlineData("pause", "media_play_pause")]
    [InlineData("pause music", "media_play_pause")]
    [InlineData("next track", "media_next")]
    [InlineData("skip song", "media_next")]
    [InlineData("previous song", "media_prev")]
    [InlineData("mute", "volume_mute")]
    [InlineData("volume up", "volume_up")]
    [InlineData("turn down the volume", "volume_down")]
    public void Media_Phrases_Route_Local_As_Keys(string input, string key)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("press");
        decision.Target.Should().Be(key);
    }

    [Theory]
    [InlineData("maximize", "win+up")]
    [InlineData("maximize window", "win+up")]
    [InlineData("minimize window", "win+down")]
    [InlineData("snap left", "win+left")]
    [InlineData("snap right", "win+right")]
    [InlineData("show desktop", "win+d")]
    [InlineData("task view", "win+tab")]
    [InlineData("switch window", "alt+tab")]
    [InlineData("close window", "alt+f4")]
    [InlineData("new tab", "ctrl+t")]
    [InlineData("refresh page", "f5")]
    public void Window_Control_Phrases_Route_Local_As_Keys(string input, string key)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("press");
        decision.Target.Should().Be(key);
    }

    [Theory]
    [InlineData("scroll down a lot", "down 6")]
    [InlineData("scroll up a little", "up 1")]
    [InlineData("scroll up three", "up 3")]
    [InlineData("scroll down two pages", "down 2")]
    [InlineData("page down", "down")]
    public void Scroll_Word_Amounts_Route_Local(string input, string target)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("scroll");
        decision.Target.Should().Be(target);
    }

    [Theory]
    [InlineData("search for cats", "https://www.google.com/search?q=cats")]
    [InlineData("google cats", "https://www.google.com/search?q=cats")]
    [InlineData("look up cats", "https://www.google.com/search?q=cats")]
    [InlineData("search youtube for cats", "https://www.youtube.com/results?search_query=cats")]
    [InlineData("github dotnet", "https://github.com/search?q=dotnet")]
    public void Web_Search_Routes_Local_Open(string input, string url)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("open");
        decision.Target.Should().Be(url);
    }

    [Fact]
    public void Web_Search_Rejects_Multi_Step_Queries()
    {
        var decision = Route("search for flights and open first result");
        decision.Kind.Should().Be(RouteKind.Vision);
    }

    [Theory]
    [InlineData("go to youtube", "https://www.youtube.com")]
    [InlineData("visit github.com", "https://github.com")]
    [InlineData("take me to gmail", "https://mail.google.com")]
    public void Common_Sites_Route_Local_Open(string input, string url)
    {
        var decision = Route(input);
        decision.Kind.Should().Be(RouteKind.Local);
        decision.Intent.Should().Be("open");
        decision.Target.Should().Be(url);
    }
}
