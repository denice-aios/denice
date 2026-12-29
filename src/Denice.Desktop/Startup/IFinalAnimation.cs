// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Startup;

/// <summary>
/// The start's final animation, the coin's turn to the THUMP, of the plan a boundary was armed for, as the boundary's decision
/// reads it (<see cref="StartupCoordinator.Boundary"/>): whether a frame submitted to the screen showed the turn finished,
/// how far the latest frame submitted to the screen is behind the moment of the decision, and the longest wait between two
/// such frames since the finish was planned. Read on the audio thread inside the decision: lock- and allocation-free.
/// </summary>
internal interface IFinalAnimation
{
    /// <summary>Gets a value indicating whether a frame submitted to the screen showed this plan's coin turn finished.</summary>
    bool TurnShown { get; }

    /// <summary>Gets how far the latest frame shown on screen is behind now, in nanoseconds; <see cref="long.MaxValue"/> before any.</summary>
    long BehindNanoseconds { get; }

    /// <summary>Gets the longest wait between two frames shown on screen since the finish was planned, in nanoseconds.</summary>
    long LongestGapNanoseconds { get; }

    /// <summary>
    /// Gets how far behind the decision the latest frame on screen may be, in nanoseconds: two slots of the frame clock, the
    /// frame being drawn and the frame being presented.
    /// </summary>
    long AllowedBehindNanoseconds { get; }
}
