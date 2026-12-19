using System;
using FluentAssertions;
using Freefall.Windows;
using Xunit;

namespace Freefall.Windows.Tests;

public class AndroidBridgeTests
{
    [Theory]
    [InlineData("open Zomato on my phone", "open_app", "Zomato")]
    [InlineData("open Zomato on my android", "open_app", "Zomato")]
    [InlineData("open Zomato on my mobile", "open_app", "Zomato")]
    [InlineData("Open Zomato ON MY PHONE", "open_app", "Zomato")]
    [InlineData("send the invoice to Priya on my phone", "command", "send the invoice to Priya")]
    [InlineData("check the weather on my phone", "command", "check the weather")]
    public void TryParse_splits_action_and_target(string text, string action, string target)
    {
        AndroidBridge.TryParse(text, out var gotAction, out var gotTarget, out var raw).Should().BeTrue();
        gotAction.Should().Be(action);
        gotTarget.Should().Be(target);
        raw.Should().Be(text.Trim());
    }

    [Theory]
    [InlineData("open Zomato")]
    [InlineData("open Zomato on my desktop")]
    [InlineData("scroll down")]
    [InlineData("")]
    public void TryParse_leaves_ordinary_commands_alone(string text)
    {
        AndroidBridge.TryParse(text, out _, out _, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("open_app", "Zomato", false)]
    [InlineData("open_url", "https://example.com", false)]
    [InlineData("share", "the report to Priya", true)]
    [InlineData("command", "send a message to mum", true)]
    [InlineData("command", "order a pizza", true)]
    [InlineData("command", "delete my photos", true)]
    [InlineData("command", "check the weather", false)]
    public void IsSensitive_covers_people_and_money(string action, string target, bool expected)
    {
        AndroidBridge.IsSensitive(action, target).Should().Be(expected);
    }

    [Theory]
    [InlineData("http://192.168.1.5:8765", "http://192.168.1.5:8765")]
    [InlineData("192.168.1.5:8765/", "http://192.168.1.5:8765")]
    [InlineData(" https://phone.local:9000// ", "https://phone.local:9000")]
    [InlineData("", "")]
    public void NormalizeUrl_adds_a_scheme_and_trims(string input, string expected)
    {
        AndroidBridge.NormalizeUrl(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("ws://127.0.0.1:8765/v1/session", "http://127.0.0.1:8765")]
    [InlineData("ws://192.168.1.9:9000/v1/session", "http://192.168.1.9:9000")]
    [InlineData("", "")]
    [InlineData("not a url", "")]
    public void UrlFromBrain_follows_the_listener(string brainUrl, string expected)
    {
        AndroidBridge.UrlFromBrain(brainUrl).Should().Be(expected);
    }
}