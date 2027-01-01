// Copyright (c) Denice.ai. All rights reserved.

using System;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The start's one committed transition to Online, as the desktop's start owner commits it: the only source of the start's
/// ready and thump. The composition binds it, and the start's timeline follows only the bound one; no caller can hand a
/// timeline another. It offers no way to go Online; it only tells of it.
/// </summary>
public interface IStartupOnline
{
    /// <summary>
    /// Has <paramref name="online"/> run once, on the thread that publishes the committed transition, with the boundary's
    /// moment in host nanoseconds; at once, on the caller's thread, when it is already published.
    /// </summary>
    /// <param name="online">Told the moment the start went Online.</param>
    void WhenOnline(Action<long> online);
}
