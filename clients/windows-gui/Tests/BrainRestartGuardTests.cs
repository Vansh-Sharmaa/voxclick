using System;
using FluentAssertions;
using Freefall.Windows;
using Xunit;

namespace Freefall.Windows.Tests;

public class BrainRestartGuardTests
{
    [Fact]
    public void A_death_is_followed_by_a_restart()
    {
        var guard = new BrainRestartGuard();
        guard.Allow(DateTime.UtcNow).Should().BeTrue();
    }

    [Fact]
    public void A_crash_loop_stops_after_the_cap()
    {
        var guard = new BrainRestartGuard();
        var now = DateTime.UtcNow;
        for (var i = 0; i < BrainRestartGuard.MaxRestarts; i++)
        {
            guard.Allow(now).Should().BeTrue($"restart {i + 1} is inside the budget");
        }

        guard.Allow(now).Should().BeFalse("a brain that dies on every start must not be stormed");
    }

    [Fact]
    public void A_session_that_stayed_up_restores_the_budget()
    {
        var guard = new BrainRestartGuard();
        var now = DateTime.UtcNow;
        for (var i = 0; i < BrainRestartGuard.MaxRestarts; i++)
        {
            guard.Allow(now);
        }

        guard.Allow(now).Should().BeFalse();

        // Ten minutes of healthy use: the next death is not part of a loop.
        guard.Alive(BrainRestartGuard.Healthy + TimeSpan.FromMinutes(9));
        guard.Allow(now).Should().BeTrue();
    }

    [Fact]
    public void A_session_that_barely_came_up_does_not_restore_the_budget()
    {
        var guard = new BrainRestartGuard();
        var now = DateTime.UtcNow;
        for (var i = 0; i < BrainRestartGuard.MaxRestarts; i++)
        {
            guard.Allow(now);
        }

        guard.Allow(now).Should().BeFalse();

        // It said hello and died at once: still a crash loop.
        guard.Alive(TimeSpan.FromSeconds(1));
        guard.Allow(now).Should().BeFalse();
    }

    [Fact]
    public void Deaths_spread_wider_than_the_window_get_a_fresh_budget()
    {
        var guard = new BrainRestartGuard();
        var start = DateTime.UtcNow;
        for (var i = 0; i < BrainRestartGuard.MaxRestarts; i++)
        {
            guard.Allow(start);
        }

        guard.Allow(start).Should().BeFalse();

        // Long after the window, an isolated death is not a crash loop.
        guard.Allow(start + BrainRestartGuard.Window + TimeSpan.FromSeconds(1)).Should().BeTrue();
    }
}