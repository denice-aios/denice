// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The beats of a showing on the orb's stack (<see cref="OrbStage"/>), which the bake stores (<see cref="OrbMotionBake"/>)
/// so the orb only plays them, as the boot show's are (<see cref="BootShow"/>): the core gathers from the idle orb into the
/// figure over <see cref="GatherSteps"/> steps, as long as the boot show's mark takes to form (frames 40 to 80), holds it,
/// and releases it back over <see cref="ReleaseSteps"/>; one figure becomes the next directly over
/// <see cref="ChangeSteps"/>; a logo that flips turns its coin half a turn over <see cref="FlipSteps"/>, the boot show's
/// pace (a full turn in 2.0 s); and a held text sways about its upright axis by <see cref="SwayDegrees"/> each way over
/// <see cref="SwaySteps"/>, so its depth shows (Tim, Dec 15: "(a) a slow sway of a few degrees while held, baked into the
/// motion"). Every beat is a whole number of shared keyframes, so each starts and ends on one. The figure's look is the idle
/// orb's, the core become the figure by its morph alone.
/// </summary>
internal static class OrbShowingBeats
{
    /// <summary>The steps the core takes to gather into the figure: the boot show's mark beat, frames 40 to 80.</summary>
    internal const int GatherSteps = 4;

    /// <summary>The steps the figure takes to release back to the idle orb.</summary>
    internal const int ReleaseSteps = 4;

    /// <summary>The steps one figure takes to become the next.</summary>
    internal const int ChangeSteps = 4;

    /// <summary>The steps a logo's coin takes to flip: half a turn in 1.0 s, the boot show's pace.</summary>
    internal const int FlipSteps = 6;

    /// <summary>The steps of one sway of a held text, there and back: 6 s, slow.</summary>
    internal const int SwaySteps = 36;

    /// <summary>How far a held text sways each way, in degrees: a few.</summary>
    internal const double SwayDegrees = 4;

    /// <summary>The turns a logo's coin makes as it flips: half a turn, to its back.</summary>
    internal const double FlipTurns = 0.5;

    /// <summary>The seconds the core takes to gather into the figure.</summary>
    internal const double GatherSeconds = GatherSteps * OrbGraph.KeySeconds;

    /// <summary>The seconds the figure takes to release.</summary>
    internal const double ReleaseSeconds = ReleaseSteps * OrbGraph.KeySeconds;

    /// <summary>The seconds one figure takes to become the next.</summary>
    internal const double ChangeSeconds = ChangeSteps * OrbGraph.KeySeconds;

    /// <summary>The seconds a coin takes to flip.</summary>
    internal const double FlipSeconds = FlipSteps * OrbGraph.KeySeconds;

    /// <summary>The seconds of one sway.</summary>
    internal const double SwaySeconds = SwaySteps * OrbGraph.KeySeconds;

    /// <summary>Gets the figure held: the idle orb with its core become the figure.</summary>
    internal static OrbLook HeldLook => OrbLook.Idle with { Morph = 1 };

    /// <summary>The look as the core gathers into the figure: the idle orb, its core becoming the figure.</summary>
    /// <param name="seconds">The time into the gather.</param>
    /// <returns>The look.</returns>
    internal static OrbLook GatherLook(double seconds) => OrbLook.Idle with { Morph = OrbLook.Smooth(seconds / GatherSeconds) };

    /// <summary>The look as the figure releases: the idle orb, its core leaving the figure.</summary>
    /// <param name="seconds">The time into the release.</param>
    /// <returns>The look.</returns>
    internal static OrbLook ReleaseLook(double seconds) => OrbLook.Idle with { Morph = 1 - OrbLook.Smooth(seconds / ReleaseSeconds) };

    /// <summary>How far one figure has become the next, 0..1.</summary>
    /// <param name="seconds">The time into the change.</param>
    /// <returns>The share.</returns>
    internal static double ChangeAt(double seconds) => OrbLook.Smooth(seconds / ChangeSeconds);

    /// <summary>The coin's turns as it flips: evenly, as the boot show's coin turns.</summary>
    /// <param name="seconds">The time into the flip.</param>
    /// <returns>The turns.</returns>
    internal static double FlipAt(double seconds) => FlipTurns * Math.Clamp(seconds / FlipSeconds, 0, 1);

    /// <summary>
    /// The look as the boot show's jitter goes into a figure, over the gather's steps: from the jitter's look as the mark has
    /// left (<see cref="BootShow.OpenFrom"/>), its living core becoming the figure and its knock settling, to the held figure.
    /// The shell's share of the look is the boot show's opening, which plays on as it does today.
    /// </summary>
    /// <param name="seconds">The time since the mark left.</param>
    /// <returns>The look.</returns>
    internal static OrbLook JitterToFigureLook(double seconds)
    {
        OrbLook from = BootShow.LookAt(BootShow.OpenFrom);
        OrbLook to = HeldLook;
        double u = OrbLook.Smooth(seconds / GatherSeconds);
        return new OrbLook(
            Mix(from.Radius, to.Radius, u),
            Mix(from.Density, to.Density, u),
            Mix(from.Filaments, to.Filaments, u),
            Mix(from.Core, to.Core, u),
            Mix(from.Morph, to.Morph, u),
            Mix(from.Jitter, to.Jitter, u),
            Mix(from.Fade, to.Fade, u));
    }

    /// <summary>A held text's sway about its upright axis, in radians: from still, one way, back and the other way.</summary>
    /// <param name="seconds">The time into one sway.</param>
    /// <returns>The angle.</returns>
    internal static double SwayAt(double seconds) => SwayDegrees * Math.PI / 180 * Math.Sin(2 * Math.PI * seconds / SwaySeconds);

    private static double Mix(double from, double to, double u) => from + ((to - from) * u);
}
