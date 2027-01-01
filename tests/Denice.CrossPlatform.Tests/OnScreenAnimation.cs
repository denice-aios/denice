// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Startup;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The final animation as a test sets it, where no frames are drawn: how far the latest frame on screen is behind the
/// boundary's decision. <see cref="Drawn"/> is one shown up to the decision.
/// </summary>
internal sealed class OnScreenAnimation : IFinalAnimation
{
    /// <summary>Two slots of the 60-a-second frame clock, as the run's frames allow.</summary>
    internal const long TwoSlots = 2 * 1_000_000_000L / 60;

    /// <inheritdoc />
    public bool TurnShown => Turned;

    /// <inheritdoc />
    public long BehindNanoseconds => Behind;

    /// <inheritdoc />
    public long LongestGapNanoseconds => Behind;

    /// <inheritdoc />
    public long AllowedBehindNanoseconds => TwoSlots;

    /// <summary>Gets an animation whose latest frame on screen is the one at the decision.</summary>
    internal static IFinalAnimation Drawn { get; } = new OnScreenAnimation();

    /// <summary>Gets or sets how far the latest frame on screen is behind the decision, in nanoseconds.</summary>
    internal long Behind { get; set; }

    /// <summary>Gets or sets a value indicating whether a frame on screen showed the coin's turn finished.</summary>
    internal bool Turned { get; set; } = true;
}
