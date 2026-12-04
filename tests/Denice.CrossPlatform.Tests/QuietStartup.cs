// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Engine;

namespace Denice.CrossPlatform.Tests;

/// <summary>The start's timeline for a desktop fixture that does not report its start: the real timeline, writing nowhere.</summary>
internal static class QuietStartup
{
    /// <summary>Creates a timeline counted from now on <paramref name="clock"/> whose lines are discarded.</summary>
    /// <param name="clock">The fixture's clock.</param>
    /// <returns>The timeline.</returns>
    internal static IStartupTimeline Create(TimeProvider clock) => StartupTimeline.Create(clock, clock.GetTimestamp(), _ => { });
}
