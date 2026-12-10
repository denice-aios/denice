// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// A Degraded jerk's slices as the scene shows them: which slice a shown point lies in, and where its slice's shove puts
/// it. Shown points are in scene coordinates, down positive; the jerk's are the orb's units as seen, up positive, a unit
/// being <see cref="Unit"/> scene points out from <see cref="Centre"/>.
/// </summary>
/// <param name="Jerk">The jerk, or <see langword="null"/> for none.</param>
/// <param name="Centre">The orb's centre, in scene coordinates.</param>
/// <param name="Unit">The scene points one of the orb's units spans as seen.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct OrbSlices(OrbJerk? Jerk, SKPoint Centre, double Unit)
{
    // How far across the slices a shown point lies is affine in its scene coordinates: worked out once, from the jerk's own
    // measure at three shown points, so each point costs two multiplies and two adds.
    private readonly double _across = Jerk?.Across(-Centre.X / Unit, Centre.Y / Unit) ?? 0;
    private readonly double _acrossPerX = Jerk is { } jerk ? jerk.Across((1 - Centre.X) / Unit, Centre.Y / Unit) - jerk.Across(-Centre.X / Unit, Centre.Y / Unit) : 0;
    private readonly double _acrossPerY = Jerk is { } jerk ? jerk.Across(-Centre.X / Unit, (Centre.Y - 1) / Unit) - jerk.Across(-Centre.X / Unit, Centre.Y / Unit) : 0;
    private readonly SKPoint[]? _shoves;
    private readonly int _first;
    private readonly int _count;

    private OrbSlices(OrbJerk? jerk, SKPoint centre, double unit, SKPoint[] shoves, int first, int count)
        : this(jerk, centre, unit)
    {
        _shoves = shoves;
        _first = first;
        _count = count;
    }

    /// <summary>Gets a value indicating whether lines are cut at the slices' edges now: while the orb is torn by a shove.</summary>
    internal bool Cutting => Jerk is not null;

    /// <summary>Gets how far across the slices a shown point lies, counted in slices.</summary>
    /// <param name="point">The shown point.</param>
    /// <returns>The slices across; its whole part is the point's slice.</returns>
    internal double Across(SKPoint point) => _across + (point.X * _acrossPerX) + (point.Y * _acrossPerY);

    /// <summary>Gets a shown point moved by its own slice's shove.</summary>
    /// <param name="point">The shown point.</param>
    /// <returns>The point, shoved.</returns>
    internal SKPoint Shoved(SKPoint point) => Jerk is null ? point : Shoved(point, (int)Math.Floor(Across(point)));

    /// <summary>Gets a shown point moved by a given slice's shove: a point on a slice's edge, taken with either slice.</summary>
    /// <param name="point">The shown point.</param>
    /// <param name="slice">The slice whose shove moves it.</param>
    /// <returns>The point, shoved.</returns>
    internal SKPoint Shoved(SKPoint point, int slice) => point + Shove(slice);

    /// <summary>Gets a slice's shove as shown, in scene points, down positive: from the worked-out shoves where it has them.</summary>
    /// <param name="slice">The slice.</param>
    /// <returns>The shove, or none.</returns>
    internal SKPoint Shove(int slice)
    {
        int at = slice - _first;
        if (_shoves is not null && (uint)at < (uint)_count)
        {
            return _shoves[at];
        }

        return Jerk is { } jerk ? Shown(jerk.SliceShove(slice)) : SKPoint.Empty;
    }

    /// <summary>
    /// Gets these slices with every shove within a reach of the centre worked out once into a buffer, as shown, so a frame's
    /// many points each look their slice's shove up instead of working it out.
    /// </summary>
    /// <param name="shoves">The buffer, kept from frame to frame; slices past its length are worked out as needed.</param>
    /// <param name="reach">How far from the centre the shoves are worked out, in scene points.</param>
    /// <returns>The slices.</returns>
    internal OrbSlices Worked(SKPoint[] shoves, double reach)
    {
        ArgumentNullException.ThrowIfNull(shoves);
        if (Jerk is not { } jerk)
        {
            return this;
        }

        double units = reach / Unit;
        double[] corners = [jerk.Across(-units, -units), jerk.Across(units, -units), jerk.Across(-units, units), jerk.Across(units, units)];
        int first = (int)Math.Floor(corners.Min());
        int count = Math.Min(shoves.Length, (int)Math.Floor(corners.Max()) - first + 1);
        for (int at = 0; at < count; at++)
        {
            shoves[at] = Shown(jerk.SliceShove(first + at));
        }

        return new OrbSlices(jerk, Centre, Unit, shoves, first, count);
    }

    // A shove in the orb's units, up positive, as shown: in scene points, down positive.
    private SKPoint Shown(SKPoint shove) => new((float)(shove.X * Unit), (float)(-shove.Y * Unit));
}
