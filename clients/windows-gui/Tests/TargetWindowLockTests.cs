using System;
using FluentAssertions;
using Xunit;
using VoxClick.Windows;

namespace VoxClick.Windows.Tests;

public class TargetWindowLockTests
{
    [Fact]
    public void Fails_Closed_When_Hwnd_Is_Zero()
    {
        var lockObj = new TargetWindowLock(IntPtr.Zero);
        lockObj.IsSameActiveWindow(() => IntPtr.Zero).Should().BeFalse();
        lockObj.IsSameActiveWindow(() => new IntPtr(1234)).Should().BeFalse();
    }

    [Fact]
    public void Returns_True_Only_When_Foreground_Matches_Locked_Hwnd()
    {
        var target = new IntPtr(4242);
        var lockObj = new TargetWindowLock(target);
        lockObj.IsSameActiveWindow(() => new IntPtr(4242)).Should().BeTrue();
        lockObj.IsSameActiveWindow(() => new IntPtr(9999)).Should().BeFalse();
        lockObj.IsSameActiveWindow(() => IntPtr.Zero).Should().BeFalse();
    }
}
