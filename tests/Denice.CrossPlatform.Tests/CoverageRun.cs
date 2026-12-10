// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Whether this process runs the product's code instrumented for coverage: coverlet adds a hit tracker type to every
/// assembly it instruments, so the product's own desktop assembly says so, in the test host and in a fixture child alike.
/// Coverage slows the code many times over, so a real-time limit (sound and picture in sync, the orb's cost) is enforced
/// only in the pass without coverage; the coverage pass runs the same tests and checks everything else (Tim, 2026-12-10).
/// </summary>
internal static class CoverageRun
{
    // The namespace of the hit tracker coverlet adds to each assembly it instruments.
    private const string TrackerNamespace = "Coverlet.Core.Instrumentation.Tracker";

    /// <summary>Gets a value indicating whether the product's code in this process is instrumented for coverage.</summary>
    internal static bool Instrumented { get; } = typeof(OrbScene).Assembly.GetTypes().Any(type => string.Equals(type.Namespace, TrackerNamespace, StringComparison.Ordinal));

    /// <summary>
    /// Checks a real-time limit unless the code is instrumented for coverage, which slows it many times over; the
    /// measurement is logged either way.
    /// </summary>
    /// <param name="check">The limit's check.</param>
    /// <param name="log">Writes why the limit was not enforced.</param>
    /// <param name="what">The limit, as the log names it.</param>
    internal static void RealTimeLimit(Action check, Action<string> log, string what)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(log);
        if (Instrumented)
        {
            log($"{what}: not enforced in the coverage pass (the code is instrumented for coverage); the pass without coverage enforces it.");
            return;
        }

        check();
    }
}
