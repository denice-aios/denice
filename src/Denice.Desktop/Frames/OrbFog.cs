// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The fog's stored motion, part of the orb's (<see cref="OrbMotion"/>): the fog rig (<see cref="OrbRig"/>), whose keyframe
/// poses and routes move the fog as the core rig moves the core, so the fog can take shapes and move between expressions
/// through the keyframes; and its stream paths (<see cref="OrbStreams"/>), along which the particles flow out from the core
/// to the crust, one set for the base design, which keeps every sudden change to 3 a second, and one for the faster mode.
/// </summary>
internal sealed class OrbFog
{
    private OrbFog(OrbRig rig, OrbStreams steady, OrbStreams faster)
    {
        Rig = rig;
        Steady = steady;
        Faster = faster;
    }

    /// <summary>Gets the fog rig: the streams follow it.</summary>
    internal OrbRig Rig { get; }

    /// <summary>Gets the base design's streams: each particle's sudden changes at least a third of a second apart.</summary>
    internal OrbStreams Steady { get; }

    /// <summary>Gets the faster mode's streams, played while the OS Reduce Motion setting is off.</summary>
    internal OrbStreams Faster { get; }

    /// <summary>Creates the fog's stored motion from its parts.</summary>
    /// <param name="rig">The fog rig.</param>
    /// <param name="steady">The base design's streams.</param>
    /// <param name="faster">The faster mode's streams.</param>
    /// <returns>The fog.</returns>
    internal static OrbFog Create(OrbRig rig, OrbStreams steady, OrbStreams faster)
    {
        ArgumentNullException.ThrowIfNull(rig);
        ArgumentNullException.ThrowIfNull(steady);
        ArgumentNullException.ThrowIfNull(faster);
        return new OrbFog(rig, steady, faster);
    }

    /// <summary>Gets the streams a mode plays.</summary>
    /// <param name="faster">Whether the faster mode plays.</param>
    /// <returns>The streams.</returns>
    internal OrbStreams Streams(bool faster) => faster ? Faster : Steady;
}
