// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>The application pages a test makes ready, and the waits asked of them.</summary>
internal sealed class TestPages
{
    private readonly ConcurrentDictionary<long, TaskCompletionSource<PageReadiness>> _pages = new();
    private readonly ConcurrentQueue<long> _asked = new();
    private int _stopped;

    /// <summary>Gets each revision a wait was asked for, in order.</summary>
    internal IReadOnlyList<long> Asked => [.. _asked];

    /// <summary>Gets how many waits were stopped before their page was ready.</summary>
    internal int Stopped => Volatile.Read(ref _stopped);

    /// <summary>A revision's page is ready, its check answered at a moment.</summary>
    /// <param name="pageRevision">The revision.</param>
    /// <param name="at">When its check answered, the clock's timestamp.</param>
    internal void Ready(long pageRevision, long at) => _ = Source(pageRevision).TrySetResult(new PageReadiness(pageRevision, at));

    /// <summary>Notes a wait asked of a revision.</summary>
    /// <param name="pageRevision">The revision.</param>
    internal void Ask(long pageRevision) => _asked.Enqueue(pageRevision);

    /// <summary>Notes a wait stopped before its page was ready.</summary>
    internal void Stop() => Interlocked.Increment(ref _stopped);

    /// <summary>A revision's readiness, once the test makes it ready.</summary>
    /// <param name="pageRevision">The revision.</param>
    /// <returns>The readiness.</returns>
    internal Task<PageReadiness> Page(long pageRevision) => Source(pageRevision).Task;

    private TaskCompletionSource<PageReadiness> Source(long pageRevision) =>
        _pages.GetOrAdd(pageRevision, _ => new TaskCompletionSource<PageReadiness>(TaskCreationOptions.RunContinuationsAsynchronously));
}
