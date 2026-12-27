// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux frames thread priority (<see cref="IDisplayThreadPriority"/>): an ordinary user's thread has no level above its
/// process's, so the thread is left where it is and the run's output says why.
/// </summary>
public sealed class LinuxDisplayThreadPriorityTests
{
    [Fact]
    public void TheThreadIsLeftAtItsProcesssLevelAndTheReasonIsGiven()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        IDisplayThreadPriority priority = ServiceLookup.Get<IDisplayThreadPriority>();
        ThreadPriority before = Thread.CurrentThread.Priority;

        priority.SetCallingThreadToDisplayLevel().Should().Be("priority unchanged: Linux raises a thread only with CAP_SYS_NICE or a raised RLIMIT_NICE");
        Thread.CurrentThread.Priority.Should().Be(before);
    }
}
