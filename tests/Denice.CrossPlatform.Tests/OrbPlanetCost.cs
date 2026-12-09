// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The planet orb's parts, each timed alone by <see cref="OrbPlanetCostTests"/>, and the vertices a frame hands to Skia:
/// the fog's lanes read for every live particle's ribbon (each lane's particles, 23 places each), which is all the fog's
/// motion costs the CPU now that it is stored. The crust's feeding is the GPU's.
/// </summary>
internal static class OrbPlanetCost
{
    /// <summary>Gets the vertices the last frame handed to Skia.</summary>
    /// <param name="scene">The scene, after a frame.</param>
    /// <returns>The vertices.</returns>
    internal static int Vertices(OrbScene scene) => scene.PlanetVertices;

    /// <summary>Gets each part's work for a frame at a time of the frame clock.</summary>
    /// <param name="slot">The orb's slot.</param>
    /// <returns>Each part's name and work.</returns>
    internal static IEnumerable<Part> Parts(SKRect slot)
    {
        _ = slot;
        OrbFog fog = OrbMotion.Stored.Fog;
        float sink = 0;
        yield return new Part("fog lanes read for every ribbon", seconds =>
        {
            double now = seconds * OrbOpening.FramesPerSecond;
            for (int lane = 0; lane < fog.Lanes; lane++)
            {
                for (long born = fog.LastBorn(lane, now); now - born < fog.Frames[lane]; born -= OrbFog.Ring)
                {
                    for (int place = 0; place < 23; place++)
                    {
                        sink += fog.Place(lane, born, now - born - (place * 35.0 / 22)).X;
                    }
                }
            }

            GC.KeepAlive(sink);
        });
    }

    /// <summary>Gets the bytes the stored motion holds once read: every stored number.</summary>
    /// <param name="motion">The motion.</param>
    /// <returns>The bytes.</returns>
    internal static long Held(OrbMotion motion)
    {
        long floats = 0;
        foreach (OrbRig rig in new[] { motion.Core, motion.Shell })
        {
            floats += rig.PrimaryRest.Length + rig.ControlRest.Length + rig.KeyPoses.Length + rig.KeyTangents.Length + rig.RouteSamples.Length;
        }

        floats += motion.Fog.Places.Length + motion.Fog.Landings.Length + motion.Fog.Drives.Length + (4 * motion.Fog.Lanes);
        floats += motion.Opening.Shakes.Length + motion.Opening.Looks.Sum(track => track.Length) + motion.Opening.Jitter.Sum(track => track.Length) + motion.Opening.Spin.Sum(track => track.Length);
        return floats * sizeof(float);
    }

    /// <summary>One part of a frame's work.</summary>
    /// <param name="Name">What it is.</param>
    /// <param name="Work">Its work at a time of the frame clock.</param>
    internal sealed record Part(string Name, Action<double> Work);
}
