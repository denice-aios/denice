// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows frames thread priority (<see cref="IDisplayThreadPriority"/>): the calling thread runs above normal, the level
/// Chromium gives its display-critical threads. The thread is the test's own, so no shared thread is changed.
/// </summary>
public sealed class WindowsDisplayThreadPriorityTests
{
    [Fact]
    public void TheCallingThreadRunsAboveNormal()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        IDisplayThreadPriority priority = ServiceLookup.Get<IDisplayThreadPriority>();
        string? said = null;
        ThreadPriority? set = null;
        var thread = new Thread(() =>
        {
            said = priority.SetCallingThreadToDisplayLevel();
            set = Thread.CurrentThread.Priority;
        });
        thread.Start();
        thread.Join();

        set.Should().Be(ThreadPriority.AboveNormal);
        said.Should().Be("thread priority above normal");
    }
}
