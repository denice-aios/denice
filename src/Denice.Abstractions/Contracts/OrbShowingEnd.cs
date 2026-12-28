// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>How a showing on the orb's stack ended (<see cref="OrbShowingResult"/>).</summary>
public enum OrbShowingEnd
{
    /// <summary>It was shown and held for its whole hold.</summary>
    Shown,

    /// <summary>It was shown, its hold cut short.</summary>
    Shortened,

    /// <summary>A higher priority cut in; it expired and does not come back.</summary>
    Interrupted,

    /// <summary>Its caller cancelled it.</summary>
    Cancelled,

    /// <summary>It was refused: what it asked for cannot be shown; the reason says why.</summary>
    Refused,
}
