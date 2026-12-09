// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The planet orb's parts, each timed alone by <see cref="OrbPlanetCostTests"/>, and the vertices a frame hands to Skia:
/// the fog's flow moved on a tick, and the crust fed by its landings; the ribbons (3 vertices across each of a live
/// particle's 36 places) and the crust's links (3 across each end).
/// </summary>
internal static class OrbPlanetCost
{
    /// <summary>Gets the vertices the last frame handed to Skia.</summary>
    /// <param name="scene">The scene, after a frame.</param>
    /// <returns>The vertices.</returns>
    internal static int Vertices(OrbScene scene)
    {
        int alive = Enumerable.Range(0, OrbFlow.Count).Count(scene.Flow.Alive);
        return (alive * OrbFlow.Trail * 3) + (scene.CrustLinks.Length / 2 * 2 * 3);
    }

    /// <summary>Gets each part's work for a frame at a time of the frame clock.</summary>
    /// <param name="slot">The orb's slot.</param>
    /// <returns>Each part's name and work.</returns>
    internal static IEnumerable<Part> Parts(SKRect slot)
    {
        _ = slot;
        OrbFlow flow = OrbFlow.Create();
        OrbCrust crust = OrbCrust.Create(OrbParticles.Create());
        yield return new Part("fog flow moved a tick", seconds => flow.MoveTo(seconds, faster: true));
        yield return new Part("crust fed by the landings", _ => crust.Feed(flow, (2 * Math.PI / OrbScene.FogTurnSeconds) - (2 * Math.PI / OrbScene.CrustTurnSeconds)));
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

        floats += motion.Opening.Shakes.Length + motion.Opening.Looks.Sum(track => track.Length) + motion.Opening.Jitter.Sum(track => track.Length) + motion.Opening.Spin.Sum(track => track.Length);
        return floats * sizeof(float);
    }

    /// <summary>One part of a frame's work.</summary>
    /// <param name="Name">What it is.</param>
    /// <param name="Work">Its work at a time of the frame clock.</param>
    internal sealed record Part(string Name, Action<double> Work);
}
