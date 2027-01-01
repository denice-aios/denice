// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Tests;

/// <summary>The OS's display priority with no OS: it records each thread raised and changes nothing.</summary>
internal sealed class RecordedThreadPriority : IDisplayThreadPriority
{
    /// <summary>The description each raise returns.</summary>
    internal const string Raised = "raised by the test";

    /// <summary>Gets the threads raised, in order.</summary>
    internal ConcurrentQueue<Thread> Threads { get; } = new();

    /// <inheritdoc />
    public string SetCallingThreadToDisplayLevel()
    {
        Threads.Enqueue(Thread.CurrentThread);
        return Raised;
    }
}
