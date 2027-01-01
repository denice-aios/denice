// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The core and fog layer's rig for one frame (<see cref="Move"/>), which the fog's strings are carried by, and the active
/// core's points placed for one frame from the stored motion (<see cref="OrbMotion"/>), before they are turned,
/// sized and drawn: the core rig evaluated on the frame's step and route, the core's points following it through their ties
/// (<see cref="OrbSkin"/>). The core's points have two patterns at rest, the nexus (the living core) and a figure
/// (<see cref="OrbFigure"/>: the Adaptive AI Enterprise mark at boot, or what a showing on the orb's stack shows), each tied
/// to the core rig where it lies, and each point moves from one to the other by the look's morph and its own stagger. One
/// figure becomes the next the same way, each point by its own stagger in the change; a logo that flips becomes its back as
/// its coin turns. The planet's crust turns as one body and its fog is a flow (<see cref="OrbCrust"/>, <see cref="OrbFog"/>),
/// so neither follows the shell rig. Positions are in the orb's units; the orb (<see cref="OrbScene"/>) places the core
/// inside its turn and size. A logo's points lie on its coin's face (<see cref="OrbCoin"/>) and turn with it. The core's
/// points are worked out only while the core shows (<see cref="Place(double, Matrix4x4, in FigurePlace, FigurePlace?, double)"/>):
/// once it has faded, only the rig moves. Used by
/// one thread at a time.
/// </summary>
internal sealed class OrbBody
{
    /// <summary>The mark's half-width in the orb's units: the approved orb's, 0.86 of idle's radius.</summary>
    internal const double MarkSize = OrbScene.IdleRadius * 0.86;

    private const double MorphSpread = 0.65;

    private readonly OrbParticles _particles;
    private readonly OrbRig _coreRig;
    private readonly OrbSkin _nexusSkin;
    private readonly double[] _coreDisplacement;
    private readonly double[] _nexus;
    private readonly double[] _figure;
    private readonly double[] _before;
    private readonly double[] _side;
    private readonly double[] _core;
    private readonly double[] _coreMorph = new double[OrbParticles.CoreCount];
    private readonly SKColor[] _light = new SKColor[OrbParticles.CoreCount];
    private readonly SKColor[] _beforeLight = new SKColor[OrbParticles.CoreCount];

    private OrbBody(OrbParticles particles, OrbMotion motion)
    {
        _particles = particles;
        _coreRig = motion.Core;
        _nexusSkin = OrbSkin.Bind(particles.CoreRest, _coreRig.ControlRest);
        _coreDisplacement = new double[_coreRig.ControlRest.Length];
        _nexus = particles.CoreRest.ToArray();
        _figure = new double[_nexus.Length];
        _before = new double[_nexus.Length];
        _side = new double[_nexus.Length];
        _core = particles.CoreRest.ToArray();
    }

    /// <summary>Gets the core's points as placed: x, y and z for each, in the orb's units, already turned.</summary>
    internal ReadOnlySpan<double> Core => _core;

    /// <summary>Gets the core rig's displacement for the frame: every control point's, primaries first, x, y and z for each.</summary>
    internal ReadOnlySpan<double> Displacement => _coreDisplacement;

    /// <summary>Gets how far each core point has become the figure, 0..1.</summary>
    internal ReadOnlySpan<double> CoreMorph => _coreMorph;

    /// <summary>Gets the light each core point takes as the figure, as last placed.</summary>
    internal ReadOnlySpan<SKColor> FigureLight => _light;

    /// <summary>Creates the body over the orb's particles and the stored motion, tying the nexus to the core rig.</summary>
    /// <param name="particles">The orb's particles.</param>
    /// <param name="motion">The stored motion.</param>
    /// <returns>The body, at rest.</returns>
    internal static OrbBody Create(OrbParticles particles, OrbMotion motion)
    {
        ArgumentNullException.ThrowIfNull(particles);
        ArgumentNullException.ThrowIfNull(motion);
        return new OrbBody(particles, motion);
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

    /// <summary>
    /// Places the core's points for the frame the rig was moved to, each through its own frame: the nexus's points turned
    /// with the core, the figure's turned with the figure (a logo's exactly as its coin is), and each point between them by
    /// the morph.
    /// </summary>
    /// <param name="morph">How far the core has become the figure.</param>
    /// <param name="coreTurn">The core's turn: how the nexus's points are turned.</param>
    /// <param name="figure">The figure, its coin's turns and its sway.</param>
    internal void Place(double morph, Matrix4x4 coreTurn, in FigurePlace figure) => Place(morph, coreTurn, figure, null, 1);

    /// <summary>
    /// Places the core's points as <see cref="Place(double, Matrix4x4, in FigurePlace)"/> does while one figure becomes the
    /// next: each point from where the figure before places it to where the figure places it, by its own stagger in the change.
    /// </summary>
    /// <param name="morph">How far the core has become the figure.</param>
    /// <param name="coreTurn">The core's turn: how the nexus's points are turned.</param>
    /// <param name="figure">The figure the core becomes.</param>
    /// <param name="before">The figure it was, or <see langword="null"/> when there was none.</param>
    /// <param name="change">How far the figure before has become the figure, 0..1.</param>
    internal void Place(double morph, Matrix4x4 coreTurn, in FigurePlace figure, FigurePlace? before, double change)
    {
        if (!ReferenceEquals(figure.Figure.Rig, _coreRig))
        {
            throw new InvalidOperationException("The figure is tied to another rig than the orb's core.");
        }

        if (morph <= 0)
        {
            _nexusSkin.Pose(_particles.CoreRest, _coreDisplacement, _core);
            Turn(_core, coreTurn);
            Array.Clear(_coreMorph);
            return;
        }

        PlaceFigure(figure, _figure, _light);
        if (before is { } was && change < 1)
        {
            PlaceFigure(was, _before, _beforeLight);
            Blend(change);
        }

        if (morph >= 1)
        {
            _figure.CopyTo(_core, 0);
            Array.Fill(_coreMorph, 1);
            return;
        }

        _nexusSkin.Pose(_particles.CoreRest, _coreDisplacement, _nexus);
        Turn(_nexus, coreTurn);
        ReadOnlySpan<double> order = _particles.CoreOrder;
        for (int index = 0; index < OrbParticles.CoreCount; index++)
        {
            double m = Staggered(morph, order[index]);
            _coreMorph[index] = m;
            for (int axis = index * 3; axis < (index * 3) + 3; axis++)
            {
                _core[axis] = _nexus[axis] + ((_figure[axis] - _nexus[axis]) * m);
            }
        }
    }

    /// <summary>Turns points, x, y and z for each, by a turn.</summary>
    private static void Turn(double[] points, Matrix4x4 turn)
    {
        for (int at = 0; at < points.Length; at += 3)
        {
            var turned = Vector3.Transform(new Vector3((float)points[at], (float)points[at + 1], (float)points[at + 2]), turn);
            (points[at], points[at + 1], points[at + 2]) = (turned.X, turned.Y, turned.Z);
        }
    }

    /// <summary>A point's own share of a change that has come so far: each starts at its own stagger and all end together.</summary>
    private static double Staggered(double share, double order) => OrbLook.Smooth((share - order) / MorphSpread);

    private static SKColor Between(SKColor from, SKColor to, double share) => new(
        (byte)Math.Round(from.Red + ((to.Red - from.Red) * share)),
        (byte)Math.Round(from.Green + ((to.Green - from.Green) * share)),
        (byte)Math.Round(from.Blue + ((to.Blue - from.Blue) * share)));

    /// <summary>
    /// A figure's points for the frame, posed by the rig and turned with it, and their light: a logo that flips placed between
    /// its front and its back by how far its coin has turned.
    /// </summary>
    private void PlaceFigure(in FigurePlace place, double[] into, SKColor[] light)
    {
        Matrix4x4 turn = place.Turn;
        OrbFigure.Side front = place.Figure.Front;
        front.Skin.Pose(front.Rest, _coreDisplacement, into);
        Turn(into, turn);
        front.Light.CopyTo(light);
        double flipped = place.Flipped;
        if (place.Figure.Back is not { } back || flipped <= 0)
        {
            return;
        }

        back.Skin.Pose(back.Rest, _coreDisplacement, _side);
        Turn(_side, turn);
        ReadOnlySpan<SKColor> backLight = back.Light;
        for (int index = 0; index < OrbParticles.CoreCount; index++)
        {
            for (int axis = index * 3; axis < (index * 3) + 3; axis++)
            {
                into[axis] += (_side[axis] - into[axis]) * flipped;
            }

            light[index] = Between(light[index], backLight[index], flipped);
        }
    }

    /// <summary>The figure before becoming the figure: each point by its own stagger in the change, and its light with it.</summary>
    private void Blend(double change)
    {
        ReadOnlySpan<double> order = _particles.CoreOrder;
        for (int index = 0; index < OrbParticles.CoreCount; index++)
        {
            double m = Staggered(change, order[index]);
            for (int axis = index * 3; axis < (index * 3) + 3; axis++)
            {
                _figure[axis] = _before[axis] + ((_figure[axis] - _before[axis]) * m);
            }

            _light[index] = Between(_beforeLight[index], _light[index], m);
        }
    }
}
