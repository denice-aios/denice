// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Desktop.Browser;

/// <summary>
/// The application session the desktop run runs with (<see cref="DesktopRun.Run"/> hands it over at its start), for the
/// server's evidence (<see cref="ServerEvidence"/>) to read its snapshots: the session reaches the desktop as the run's
/// argument, not through the lookup. Thread-safe. One per process, made only in the assembly's Register method.
/// </summary>
internal sealed class DesktopRunSession
{
    private IApplicationSession? _session;

    /// <summary>Initializes a new instance of the <see cref="DesktopRunSession"/> class. Made only in the assembly's Register method.</summary>
    internal DesktopRunSession()
    {
    }

    /// <summary>Gets the run's session; null before a run has started.</summary>
    internal IApplicationSession? Session => Volatile.Read(ref _session);

    /// <summary>The desktop run started with a session.</summary>
    /// <param name="session">The session.</param>
    internal void Follow(IApplicationSession session) => Volatile.Write(ref _session, session ?? throw new ArgumentNullException(nameof(session)));
}
