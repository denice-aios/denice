// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using Denice.Abstractions.Ownership;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// A figure the orb's core becomes (<see cref="OrbBody"/>): one point at rest for each of the core's points, each with its
/// light, tied to the core rig where it lies (<see cref="OrbSkin"/>), so the figure moves with the core's motion as the AAIE
/// mark does. A logo stands on its coin (<see cref="OrbCoin"/>), its points on the coin's face; a logo that flips into a
/// second logo has the second's points on the coin's back (<see cref="Back"/>), turned half a turn so they read the right
/// way round once the coin has turned; a text has no coin and sways while it is held (<see cref="Sways"/>); an image has
/// neither. Its units are the mark's half-width (<see cref="OrbBody.MarkSize"/>), y up. Made once, before it shows: it
/// holds nothing a frame changes. It owns its coin and disposes it: each figure is made for one owner (the orb's scene for
/// its own mark, the stack for a showing waiting, then the stage that plays it, <see cref="OrbStage"/>), and no coin is
/// shared between figures. Its points are managed data, so two figures may share a side (every AAIE mark shares one).
/// </summary>
internal sealed class OrbFigure : IDisposable
{
    // The traced AAIE mark's points, made once: managed data every AAIE figure shares; each has its own coin.
    private static readonly Lazy<Side> AaieFront = new(() => Side.Of(Traced(OrbMark.Aaie, OrbCoin.Face), Matrix4x4.Identity, OrbMotion.Stored.Core));

    private OrbFigure(Side front, Side? back, [Owned] OrbCoin? coin, bool sways, OrbRig rig)
    {
        Front = front;
        Back = back;
        Coin = coin;
        Sways = sways;
        Rig = rig;
    }

    /// <summary>Gets the traced AAIE mark's points: managed data, made once, which every AAIE figure shares.</summary>
    internal static Side Aaie => AaieFront.Value;

    /// <summary>Gets the figure's points on its front: the whole figure, unless it flips.</summary>
    internal Side Front { get; }

    /// <summary>Gets the second logo's points on the coin's back, which a logo that flips becomes as its coin turns; <see langword="null"/> when it does not flip.</summary>
    internal Side? Back { get; }

    /// <summary>Gets the coin the figure stands on, which it owns, or <see langword="null"/> for a figure with none: only a logo has a coin.</summary>
    internal OrbCoin? Coin { get; }

    /// <summary>Gets a value indicating whether the figure sways while it is held: a text, so its depth shows.</summary>
    internal bool Sways { get; }

    /// <summary>Gets the core rig its points are tied to.</summary>
    internal OrbRig Rig { get; }

    /// <inheritdoc />
    public void Dispose() => Coin?.Dispose();

    /// <summary>Creates the Adaptive AI Enterprise mark on its own coin, read from the app's embedded coin file.</summary>
    /// <returns>The figure, which its caller owns.</returns>
    internal static OrbFigure CreateAaie() => new(Aaie, null, OrbCoin.Load(), sways: false, OrbMotion.Stored.Core);

    /// <summary>Creates a figure from its points, tying each of the core's points to one of them, in turn.</summary>
    /// <param name="points">The figure's points, in its units; the core's points take them in turn.</param>
    /// <param name="coin">Its coin, which the figure now owns, or <see langword="null"/>.</param>
    /// <param name="sways">Whether it sways while held.</param>
    /// <param name="rig">The core rig its points are tied to.</param>
    /// <returns>The figure.</returns>
    /// <exception cref="InvalidDataException">The figure has no points.</exception>
    internal static OrbFigure Create(IReadOnlyList<FigurePoint> points, [Owned] OrbCoin? coin, bool sways, OrbRig rig)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(points);
            ArgumentNullException.ThrowIfNull(rig);
            return new OrbFigure(Side.Of(points, Matrix4x4.Identity, rig), null, coin, sways, rig);
        }
        catch
        {
            coin?.Dispose();
            throw;
        }
    }

    /// <summary>Gets a mark's traced points as a figure's: flat at a depth, y turned up.</summary>
    /// <param name="mark">The mark's points.</param>
    /// <param name="depth">How far toward the viewer they lie, in the figure's units.</param>
    /// <returns>The points.</returns>
    internal static FigurePoint[] Traced(OrbMark mark, float depth)
    {
        ArgumentNullException.ThrowIfNull(mark);
        return [.. Enumerable.Range(0, mark.Count).Select(index => new FigurePoint(new Vector3(mark[index].X, -mark[index].Y, depth), mark[index].Light))];
    }

    /// <summary>
    /// Creates a logo flipping into a second: the first logo's points on the front, the second's on the coin's back, turned
    /// half a turn about the upright axis, standing on the coin with both marks (<see cref="OrbCoin.Flip"/>), which the
    /// figure owns.
    /// </summary>
    /// <param name="front">The first logo's points.</param>
    /// <param name="back">The second logo's points, which the figure turns to the coin's back.</param>
    /// <param name="coin">The coin with the first logo's mark on its front and the second's on its back; the figure owns it.</param>
    /// <param name="rig">The core rig its points are tied to.</param>
    /// <returns>The figure.</returns>
    internal static OrbFigure Flipping(Side front, Side back, [Owned] OrbCoin coin, OrbRig rig)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(front);
            ArgumentNullException.ThrowIfNull(back);
            ArgumentNullException.ThrowIfNull(coin);
            ArgumentNullException.ThrowIfNull(rig);
            Side turned = Side.Of(back.Points, Matrix4x4.CreateFromQuaternion(OrbCoin.Turn(0.5)), rig);
            return new OrbFigure(front, turned, coin, sways: false, rig);
        }
        catch
        {
            coin?.Dispose();
            throw;
        }
    }

    /// <summary>One side of a figure: each core point's place at rest, in the orb's units, its tie to the rig and its light.</summary>
    internal sealed class Side
    {
        private readonly double[] _rest;
        private readonly SKColor[] _light;

        private Side(FigurePoint[] points, double[] rest, SKColor[] light, OrbSkin skin)
        {
            Points = points;
            _rest = rest;
            _light = light;
            Skin = skin;
        }

        /// <summary>Gets the side's points, in the figure's units.</summary>
        internal IReadOnlyList<FigurePoint> Points { get; }

        /// <summary>Gets each core point's place at rest, in the orb's units: x, y and z for each.</summary>
        internal ReadOnlySpan<double> Rest => _rest;

        /// <summary>Gets each core point's light.</summary>
        internal ReadOnlySpan<SKColor> Light => _light;

        /// <summary>Gets each core point's tie to the core rig.</summary>
        internal OrbSkin Skin { get; }

        /// <summary>A side from its points, turned, each core point taking them in turn, tied to the rig.</summary>
        /// <param name="points">The points, in the figure's units.</param>
        /// <param name="turn">How they are turned first.</param>
        /// <param name="rig">The core rig they are tied to.</param>
        /// <returns>The side.</returns>
        internal static Side Of(IReadOnlyList<FigurePoint> points, Matrix4x4 turn, OrbRig rig)
        {
            if (points.Count == 0)
            {
                throw new InvalidDataException("A figure has no points.");
            }

            FigurePoint[] placed = [.. points.Select(point => point with { At = Vector3.Transform(point.At, turn) })];
            var rest = new double[OrbParticles.CoreCount * 3];
            var light = new SKColor[OrbParticles.CoreCount];
            for (int index = 0; index < OrbParticles.CoreCount; index++)
            {
                FigurePoint point = placed[index % placed.Length];
                rest[index * 3] = point.At.X * OrbBody.MarkSize;
                rest[(index * 3) + 1] = point.At.Y * OrbBody.MarkSize;
                rest[(index * 3) + 2] = point.At.Z * OrbBody.MarkSize;
                light[index] = point.Light;
            }

            return new Side(placed, rest, light, OrbSkin.Bind(rest, rig.ControlRest));
        }
    }
}
