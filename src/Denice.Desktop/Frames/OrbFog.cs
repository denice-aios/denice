// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The fog's stored motion (orb-planet.html's flow, baked by <see cref="OrbFogBake"/>): its lanes for the base design and
/// for the faster mode (<see cref="OrbFogLanes"/>), the shared motions every lane's steps are made from
/// (<see cref="OrbBasis"/>), and how hard the core pushes at each frame of the idle ring. The fog's particles are
/// interchangeable, so its pose repeats every ring of the motion graph's idle keyframes (<see cref="RingFrames"/>) while
/// its light keeps flowing outward: each lane is one particle's whole trip, from the core to the crust, and a new particle
/// starts down it every ring, so at each keyframe every particle has moved on along its lane and the one behind it takes
/// the place it had. Every particle still takes its full trip; the fog's turn is applied when it is drawn.
/// </summary>
internal sealed class OrbFog
{
    /// <summary>The frames of the idle ring: the fog's pose repeats every ring.</summary>
    internal const int RingFrames = OrbMotionBake.IdleKeys * OrbGraph.KeyFrames;

    /// <summary>The most particles on one lane at once: every trip is shorter than this many rings.</summary>
    internal const int Passes = 3;

    private readonly float[] _drive;

    private OrbFog(OrbBasis basis, OrbFogLanes lanes, OrbFogLanes faster, float[] drive)
    {
        Basis = basis;
        Lanes = lanes;
        FasterLanes = faster;
        _drive = drive;
    }

    /// <summary>Gets the shared motions every lane's steps are made from.</summary>
    internal OrbBasis Basis { get; }

    /// <summary>Gets the base design's lanes: each particle's sudden changes at most 3 a second.</summary>
    internal OrbFogLanes Lanes { get; }

    /// <summary>Gets the faster mode's lanes, played while the OS Reduce Motion setting is off.</summary>
    internal OrbFogLanes FasterLanes { get; }

    /// <summary>Gets how hard the core pushes at each frame of the idle ring, about 1.</summary>
    internal ReadOnlySpan<float> Drive => _drive;

    /// <summary>Creates the fog from its stored parts, checking that they line up.</summary>
    /// <param name="basis">The shared motions.</param>
    /// <param name="lanes">The base design's lanes.</param>
    /// <param name="faster">The faster mode's lanes.</param>
    /// <param name="drive">The core's push at each frame of the idle ring.</param>
    /// <returns>The fog.</returns>
    /// <exception cref="InvalidDataException">The parts do not line up.</exception>
    internal static OrbFog Create(OrbBasis basis, OrbFogLanes lanes, OrbFogLanes faster, float[] drive)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(lanes);
        ArgumentNullException.ThrowIfNull(faster);
        ArgumentNullException.ThrowIfNull(drive);
        return drive.Length == RingFrames && basis.Length == OrbGraph.KeyFrames - 1
            ? new OrbFog(basis, lanes, faster, drive)
            : throw new InvalidDataException("The orb's fog does not line up: its push is not one ring long.");
    }

    /// <summary>Gets a mode's lanes.</summary>
    /// <param name="faster">Whether the faster mode plays.</param>
    /// <returns>The lanes.</returns>
    internal OrbFogLanes For(bool faster) => faster ? FasterLanes : Lanes;
}
