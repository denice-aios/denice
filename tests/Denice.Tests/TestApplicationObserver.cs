// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Globalization;
using Denice.Engine;

namespace Denice.Tests;

/// <summary>
/// The web server's Diagnostics reporting side as a supervisor test sees it: each attempt the supervisor hands over, with
/// its published revision, and when its handle was disposed, in order, with whether the host was already being torn down.
/// </summary>
internal sealed class TestApplicationObserver : IApplicationDiagnosticsOwner
{
    private readonly ConcurrentQueue<string> _events = new();

    private TestApplicationObserver()
    {
    }

    /// <summary>Gets what happened, in order: "observe 5001 revision 2", "detach 5001 torn-down=False".</summary>
    internal IReadOnlyList<string> Events => [.. _events];

    /// <inheritdoc />
    public IDisposable Observe(IRunningApplication host, long pageRevision)
    {
        _events.Enqueue(string.Create(CultureInfo.InvariantCulture, $"observe {host.Address.Port} revision {pageRevision}"));
        return new Handle(_events, (FakeRunningApplication)host);
    }

    /// <summary>Creates the observer, nothing observed.</summary>
    /// <returns>The observer.</returns>
    internal static TestApplicationObserver Create() => new();

    private sealed class Handle(ConcurrentQueue<string> events, FakeRunningApplication host) : IDisposable
    {
        public void Dispose() =>
            events.Enqueue(string.Create(CultureInfo.InvariantCulture, $"detach {host.Address.Port} torn-down={host.Disposed}"));
    }
}
