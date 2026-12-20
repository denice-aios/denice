// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The macOS frames thread priority (<see cref="IDisplayThreadPriority"/>) against the real scheduler: a new .NET thread
/// starts at time-sharing priority 31 and is set to 47, the level macOS gives user-interactive work. No window, display or
/// GPU is needed, so it runs on every Mac leg; the thread is the test's own, so no shared thread is changed.
/// </summary>
public sealed class MacDisplayThreadPriorityTests
{
    [Fact]
    public void ANewThreadIsSetFromTheDefaultLevelToTheUserInteractiveLevel()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        IDisplayThreadPriority priority = ServiceLookup.Get<IDisplayThreadPriority>();
        string? first = null;
        string? second = null;
        var thread = new Thread(() =>
        {
            first = priority.SetCallingThreadToDisplayLevel();
            second = priority.SetCallingThreadToDisplayLevel();
        });
        thread.Start();
        thread.Join();

        first.Should().Be("time-sharing priority 47, was 31");
        second.Should().Be("time-sharing priority 47, was 47", "the thread keeps the level it was set to");
    }
}
