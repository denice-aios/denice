// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;

namespace Denice.Desktop.Frames;

/// <summary>
/// The core and fog layer's rig for one frame (<see cref="Move"/>), which the fog's strings are carried by, and the active
/// core's points placed for one frame from the stored motion (<see cref="OrbMotion"/>), before they are turned,
/// sized and drawn: the core rig evaluated on the frame's step and route, the core's points following it through their ties
/// (<see cref="OrbSkin"/>). The core's points have two patterns at rest, the nexus (the living core) and the Adaptive AI
/// Enterprise mark (<see cref="OrbMark"/>), each tied to the core rig where it lies, and each point moves from one to the
/// other by the look's morph and its own stagger. The planet's crust turns as one body and its fog is a flow
/// (<see cref="OrbCrust"/>, <see cref="OrbFog"/>), so neither follows the shell rig. Positions are in the orb's units; the
/// orb (<see cref="OrbScene"/>) places the core inside its turn and size. The mark's points lie on the coin's face
/// (<see cref="OrbCoin"/>) and turn with it. The core's points are worked out only while the core shows
/// (<see cref="Place"/>): once it has faded, only the rig moves. Used by one thread at a time.
/// </summary>
internal sealed class OrbBody
{
    /// <summary>The mark's half-width in the orb's units: the approved orb's, 0.86 of idle's radius.</summary>
    internal const double MarkSize = OrbScene.IdleRadius * 0.86;

    private const double MorphSpread = 0.65;

    private readonly OrbParticles _particles;
    private readonly OrbRig _coreRig;
    private readonly OrbSkin _nexusSkin;
    private readonly OrbSkin _markSkin;
    private readonly double[] _markRest;
    private readonly double[] _coreDisplacement;
    private readonly double[] _nexus;
    private readonly double[] _marked;
    private readonly double[] _core;
    private readonly double[] _coreMorph = new double[OrbParticles.CoreCount];

    private OrbBody(OrbParticles particles, OrbMark mark, OrbMotion motion)
    {
        _particles = particles;
        _coreRig = motion.Core;
        _markRest = MarkRest(mark);
        _nexusSkin = OrbSkin.Bind(particles.CoreRest, _coreRig.ControlRest);
        _markSkin = OrbSkin.Bind(_markRest, _coreRig.ControlRest);
        _coreDisplacement = new double[_coreRig.ControlRest.Length];
        _nexus = particles.CoreRest.ToArray();
        _marked = (double[])_markRest.Clone();
        _core = particles.CoreRest.ToArray();
    }

    /// <summary>Gets the core's points: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<double> Core => _core;

    /// <summary>Gets the core rig's displacement for the frame: every control point's, primaries first, x, y and z for each.</summary>
    internal ReadOnlySpan<double> Displacement => _coreDisplacement;

    /// <summary>Gets how far each core point has become the mark, 0..1.</summary>
    internal ReadOnlySpan<double> CoreMorph => _coreMorph;

    /// <summary>Creates the body over the orb's particles, the mark and the stored motion, tying each group to its rig.</summary>
    /// <param name="particles">The orb's particles.</param>
    /// <param name="mark">The mark the core becomes.</param>
    /// <param name="motion">The stored motion.</param>
    /// <returns>The body, at rest.</returns>
    internal static OrbBody Create(OrbParticles particles, OrbMark mark, OrbMotion motion)
    {
        ArgumentNullException.ThrowIfNull(particles);
        ArgumentNullException.ThrowIfNull(mark);
        ArgumentNullException.ThrowIfNull(motion);
        return new OrbBody(particles, mark, motion);
    }

    /// <summary>Moves the core rig for a frame: on the pose's step and route.</summary>
    /// <param name="pose">The frame's pose.</param>
    internal void Move(in OrbPose pose)
    {
        if (pose.Edge >= 0)
        {
            _coreRig.Evaluate(pose.Edge, pose.CoreRoute, pose.Seconds, _coreDisplacement);
        }
        else
        {
            Array.Clear(_coreDisplacement);
        }
    }

    /// <summary>Places the core's points for the frame the rig was moved to: between the nexus and the turned coin's face by the morph.</summary>
    /// <param name="morph">How far the core has become the mark.</param>
    /// <param name="markTurn">
    /// How the coin's face is turned in the core's own frame: the coin's turn, undoing the core's turn, so the gathered points
    /// turn with the coin alone.
    /// </param>
    internal void Place(double morph, Matrix4x4 markTurn) => PlaceCore(morph, markTurn);

    /// <summary>The mark's points at rest, one for each core point: flat, facing the camera, y up.</summary>
    private static double[] MarkRest(OrbMark mark)
    {
        var rest = new double[OrbParticles.CoreCount * 3];
        for (int index = 0; index < OrbParticles.CoreCount; index++)
        {
            OrbMark.MarkPoint point = mark[index % mark.Count];
            rest[index * 3] = point.X * MarkSize;
            rest[(index * 3) + 1] = -point.Y * MarkSize;
            rest[(index * 3) + 2] = OrbCoin.Face * MarkSize;
        }

        return rest;
    }

    /// <summary>The core's points: the nexus, the mark, or between them, each point by its own stagger in the morph.</summary>
    private void PlaceCore(double morph, Matrix4x4 markTurn)
    {
        if (morph <= 0)
        {
            _nexusSkin.Pose(_particles.CoreRest, _coreDisplacement, _core);
            Array.Clear(_coreMorph);
            return;
        }

        _markSkin.Pose(_markRest, _coreDisplacement, _marked);
        for (int at = 0; at < _marked.Length; at += 3)
        {
            var turned = Vector3.Transform(new Vector3((float)_marked[at], (float)_marked[at + 1], (float)_marked[at + 2]), markTurn);
            (_marked[at], _marked[at + 1], _marked[at + 2]) = (turned.X, turned.Y, turned.Z);
        }

        if (morph >= 1)
        {
            _marked.CopyTo(_core, 0);
            Array.Fill(_coreMorph, 1);
            return;
        }

        _nexusSkin.Pose(_particles.CoreRest, _coreDisplacement, _nexus);
        ReadOnlySpan<double> order = _particles.CoreOrder;
        for (int index = 0; index < OrbParticles.CoreCount; index++)
        {
            double m = OrbLook.Smooth((morph - order[index]) / MorphSpread);
            _coreMorph[index] = m;
            for (int axis = index * 3; axis < (index * 3) + 3; axis++)
            {
                _core[axis] = _nexus[axis] + ((_marked[axis] - _nexus[axis]) * m);
            }
        }
    }
}
