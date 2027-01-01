// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// What the orb plays in one frame: its look, and where each of its two layers is in its own motion graph
/// (<see cref="OrbGraph"/>): the core and fog layer's step (an edge) and route, and the shell layer's own step and route, and
/// the time into the step, on the keyframes' one grid. The layers walk apart and are put together only here and as the frame
/// is drawn. The orb only evaluates what is stored there.
/// </summary>
/// <param name="Look">How the orb looks: the core layer's share of it with the shell layer's.</param>
/// <param name="Edge">The core layer's edge being played, or -1 for the orb at rest.</param>
/// <param name="CoreRoute">The core layer's route for its edge.</param>
/// <param name="ShellRoute">The shell layer's route for its edge.</param>
/// <param name="Seconds">The time into the step, in seconds.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct OrbPose(OrbLook Look, int Edge, int CoreRoute, int ShellRoute, double Seconds)
{
    /// <summary>Gets the shell layer's edge being played, in its own motion graph, or -1 at rest.</summary>
    internal int ShellEdge { get; init; } = -1;

    /// <summary>Gets the coin's turns, in full turns: still, then its one full turn (two flips) in the warm-up, then still.</summary>
    internal double CoinTurns { get; init; }

    /// <summary>
    /// Gets the figure the core becomes (<see cref="OrbFigure"/>): what the showing on the orb's stack shows, or
    /// <see langword="null"/> for the orb's own, the AAIE mark on its coin.
    /// </summary>
    internal OrbFigure? Figure { get; init; }

    /// <summary>Gets the figure's sway about its upright axis, in radians: a held text's, stored with the motion.</summary>
    internal double Sway { get; init; }

    /// <summary>Gets the figure the core was before it became <see cref="Figure"/>, with its coin's turns and sway, while it changes; otherwise <see langword="null"/>.</summary>
    internal FigurePlace? Previous { get; init; }

    /// <summary>Gets how far the figure before has become <see cref="Figure"/>, 0..1: 1 when nothing changes.</summary>
    internal double Change { get; init; } = 1;

    /// <summary>Gets the time into the step's clip, from the clip's first step: a boot clip's looks and jitter are stored on it.</summary>
    internal double ClipSeconds { get; init; }

    /// <summary>Gets the jitter's stored variation, played through the jitter to start.</summary>
    internal int Variation { get; init; }

    /// <summary>Gets the keyframes the walk has passed: every <see cref="OrbGraph.SharedEvery"/>th one is shared.</summary>
    internal long Key { get; init; }

    /// <summary>
    /// Gets a value indicating whether the faster mode plays: only when the OS Reduce Motion setting is off. The base design
    /// keeps every motion to 3 a second (Tim: "My point was we should design for the reduced limit, and allow a faster mode
    /// for people who are not affected by it."; "THEY DON"T turn on REDUCED on their OS!~").
    /// </summary>
    internal bool Faster { get; init; }

    /// <summary>Gets how Degraded shows in this frame: normal unless a part is Down (<see cref="OrbDegraded"/>).</summary>
    internal OrbDegradedLook Degraded { get; init; }

    /// <summary>Gets how many times faster than the base design the orb's modifiers play.</summary>
    internal double Pace => Faster ? 2 : 1;

    /// <summary>Gets the orb at rest with a look: no step plays, so the rigs hold their rest.</summary>
    /// <param name="look">The look.</param>
    /// <returns>The pose.</returns>
    internal static OrbPose AtRest(OrbLook look) => new(look, -1, 0, 0, 0);
}
