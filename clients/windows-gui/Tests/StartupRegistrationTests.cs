using System;
using System.Diagnostics;
using System.IO;
using FluentAssertions;
using Microsoft.Win32;
using Xunit;

namespace Freefall.Windows.Tests;

public sealed class StartupRegistrationTests
{
    private const string TestValue = "VoxClick-Tests-StartupRegistration";

    private static void RemoveTestValue()
    {
        using var key = Registry.CurrentUser.CreateSubKey(StartupRegistration.RunKeyPath, writable: true);
        key?.DeleteValue(TestValue, throwOnMissingValue: false);
    }

    [Fact]
    public void Command_quotes_the_executable_and_adds_the_background_argument()
    {
        var command = StartupRegistration.Command(@"C:\Program Files\VoxClick\VoxClick.exe");
        command.Should().Be("\"C:\\Program Files\\VoxClick\\VoxClick.exe\" --background");
    }

    [Fact]
    public void Turning_it_on_writes_the_run_value_and_reading_back_agrees()
    {
        try
        {
            RemoveTestValue();
            StartupRegistration.IsEnabled(TestValue).Should().BeFalse();

            StartupRegistration.TrySetEnabled(true, TestValue, @"C:\Apps\VoxClick.exe").Should().BeTrue();
            StartupRegistration.IsEnabled(TestValue).Should().BeTrue();

            using var key = Registry.CurrentUser.OpenSubKey(StartupRegistration.RunKeyPath);
            key!.GetValue(TestValue).Should().Be("\"C:\\Apps\\VoxClick.exe\" --background");
        }
        finally
        {
            RemoveTestValue();
        }
    }

    [Fact]
    public void Turning_it_off_removes_the_value_and_is_idempotent()
    {
        try
        {
            StartupRegistration.TrySetEnabled(true, TestValue, @"C:\Apps\VoxClick.exe");
            StartupRegistration.TrySetEnabled(false, TestValue).Should().BeTrue();
            StartupRegistration.IsEnabled(TestValue).Should().BeFalse();
            // Removing it again (e.g. after a manual registry clean) still succeeds.
            StartupRegistration.TrySetEnabled(false, TestValue).Should().BeTrue();
        }
        finally
        {
            RemoveTestValue();
        }
    }

    [Fact]
    public void The_background_flag_is_parsed_and_defaults_off()
    {
        CommandLineParser.Parse(Array.Empty<string>()).Background.Should().BeFalse();
        CommandLineParser.Parse(new[] { "--background" }).Background.Should().BeTrue();
        CommandLineParser.Parse(new[] { "--background", "--self-test", "out" }).Background.Should().BeTrue();
    }
}
