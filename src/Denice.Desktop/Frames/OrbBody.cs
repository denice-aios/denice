// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// Every point of the orb placed for one frame from the stored motion (<see cref="OrbMotion"/>), before it is turned, sized
/// and drawn: the two rigs evaluated on the frame's step and routes, the sphere and the crust following the shell rig and
/// the core following the core rig (Tim: "crust ans sphere are togenter on their poitns"), each through its ties
/// (<see cref="OrbSkin"/>). The core's points have two patterns at rest, the nexus (the living core) and the Adaptive AI
/// Enterprise mark (<see cref="OrbMark"/>), each tied to the core rig where it lies, and each point moves from one to the
/// other by the look's morph and its own stagger. The sphere's particles add their cheap seeded wave (their life). Positions
/// are in the orb's units; the orb (<see cref="OrbScene"/>) places the core inside the shell's turn and size. Used by one
/// thread at a time.
/// </summary>
internal sealed class OrbBody
{
    /// <summary>The mark's half-width in the orb's units: the approved orb's, 0.86 of idle's radius.</summary>
    internal const double MarkSize = OrbScene.IdleRadius * 0.86;

    private const double LifeAmplitude = 1;
    private const double LifeX = 0.30;
    private const double LifeY = 0.36;
    private const double LifeZ = 0.33;
    private const double MorphSpread = 0.65;

    private readonly OrbParticles _particles;
    private readonly OrbRig _coreRig;
    private readonly OrbRig _shellRig;
    private readonly OrbSkin _sphereSkin;
    private readonly OrbSkin _crustSkin;
    private readonly OrbSkin _nexusSkin;
    private readonly OrbSkin _markSkin;
    private readonly double[] _markRest;
    private readonly double[] _shellDisplacement;
    private readonly double[] _coreDisplacement;
    private readonly double[] _rigged;
    private readonly double[] _sphere;
    private readonly double[] _crust;
    private readonly double[] _nexus;
    private readonly double[] _marked;
    private readonly double[] _core;
    private readonly double[] _coreMorph = new double[OrbParticles.CoreCount];
    private readonly double[] _lifeStart;

    private OrbBody(OrbParticles particles, OrbMark mark, OrbMotion motion)
    {
        _particles = particles;
        _coreRig = motion.Core;
        _shellRig = motion.Shell;
        _markRest = MarkRest(mark);
        _sphereSkin = OrbSkin.Bind(particles.Rest, _shellRig.ControlRest);
        _crustSkin = OrbSkin.Bind(particles.Crust, _shellRig.ControlRest);
        _nexusSkin = OrbSkin.Bind(particles.CoreRest, _coreRig.ControlRest);
        _markSkin = OrbSkin.Bind(_markRest, _coreRig.ControlRest);
        _shellDisplacement = new double[_shellRig.ControlRest.Length];
        _coreDisplacement = new double[_coreRig.ControlRest.Length];
        _rigged = new double[particles.Rest.Length];
        _sphere = particles.Rest.ToArray();
        _crust = particles.Crust.ToArray();
        _nexus = particles.CoreRest.ToArray();
        _marked = (double[])_markRest.Clone();
        _core = particles.CoreRest.ToArray();
        _lifeStart = LifeStart(particles.Phase);
    }

    /// <summary>Gets the sphere's particles: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<double> Sphere => _sphere;

    /// <summary>Gets the crust's points: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<double> Crust => _crust;

    /// <summary>Gets the core's points: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<double> Core => _core;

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

    /// <summary>Places every point for a frame: the rigs on the pose's step, the core between its patterns by the look's morph.</summary>
    /// <param name="pose">The frame's pose.</param>
    /// <param name="lifeSeconds">The orb's motion time, which moves the sphere's life.</param>
    internal void Move(in OrbPose pose, double lifeSeconds)
    {
        if (pose.Edge >= 0)
        {
            _shellRig.Evaluate(pose.Edge, pose.ShellRoute, pose.Seconds, _shellDisplacement);
            _coreRig.Evaluate(pose.Edge, pose.CoreRoute, pose.Seconds, _coreDisplacement);
        }
        else
        {
            Array.Clear(_shellDisplacement);
            Array.Clear(_coreDisplacement);
        }

        _sphereSkin.Pose(_particles.Rest, _shellDisplacement, _rigged);
        _crustSkin.Pose(_particles.Crust, _shellDisplacement, _crust);
        Live(lifeSeconds);
        PlaceCore(pose.Look.Morph);
    }

    /// <summary>The mark's points at rest, one for each core point: flat, facing the camera, y up.</summary>
    private static double[] MarkRest(OrbMark mark)
    {
        var rest = new double[OrbParticles.CoreCount * 3];
        for (int index = 0; index < OrbParticles.CoreCount; index++)
        {
            OrbMark.MarkPoint point = mark[index % mark.Count];
            rest[index * 3] = point.X * MarkSize;
            rest[(index * 3) + 1] = -point.Y * MarkSize;
        }

        return rest;
    }

    /// <summary>Each particle's life at the orb's start, so its life starts from its rest.</summary>
    private static double[] LifeStart(ReadOnlySpan<double> phase)
    {
        var start = new double[phase.Length * 3];
        for (int index = 0; index < phase.Length; index++)
        {
            start[index * 3] = Math.Sin(phase[index]);
            start[(index * 3) + 1] = Math.Cos(phase[index] * 1.3);
            start[(index * 3) + 2] = Math.Sin(phase[index] * 0.7);
        }

        return start;
    }

    private void Live(double t)
    {
        ReadOnlySpan<double> phase = _particles.Phase;
        for (int index = 0; index < phase.Length; index++)
        {
            int at = index * 3;
            double p = phase[index];
            _sphere[at] = _rigged[at] + (LifeAmplitude * (Math.Sin((t * LifeX) + p) - _lifeStart[at]));
            _sphere[at + 1] = _rigged[at + 1] + (LifeAmplitude * (Math.Cos((t * LifeY) + (p * 1.3)) - _lifeStart[at + 1]));
            _sphere[at + 2] = _rigged[at + 2] + (LifeAmplitude * (Math.Sin((t * LifeZ) + (p * 0.7)) - _lifeStart[at + 2]));
        }
    }

    /// <summary>The core's points: the nexus, the mark, or between them, each point by its own stagger in the morph.</summary>
    private void PlaceCore(double morph)
    {
        if (morph <= 0)
        {
            _nexusSkin.Pose(_particles.CoreRest, _coreDisplacement, _core);
            Array.Clear(_coreMorph);
            return;
        }

        _markSkin.Pose(_markRest, _coreDisplacement, _marked);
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
