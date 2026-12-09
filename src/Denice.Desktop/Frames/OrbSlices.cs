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
    /// <summary>Gets a value indicating whether lines are cut at the slices' edges now: only while a shove is not zero.</summary>
    internal bool Cutting => Jerk is { Still: false };

    /// <summary>Gets how far across the slices a shown point lies, counted in slices.</summary>
    /// <param name="point">The shown point.</param>
    /// <returns>The slices across; its whole part is the point's slice.</returns>
    internal double Across(SKPoint point) => Jerk is { } jerk ? jerk.Across(X(point), Y(point)) : 0;

    /// <summary>Gets a shown point moved by its own slice's shove.</summary>
    /// <param name="point">The shown point.</param>
    /// <returns>The point, shoved.</returns>
    internal SKPoint Shoved(SKPoint point) => Jerk is { } jerk ? Shoved(point, jerk.Slice(X(point), Y(point))) : point;

    /// <summary>Gets a shown point moved by a given slice's shove: a point on a slice's edge, taken with either slice.</summary>
    /// <param name="point">The shown point.</param>
    /// <param name="slice">The slice whose shove moves it.</param>
    /// <returns>The point, shoved.</returns>
    internal SKPoint Shoved(SKPoint point, int slice)
    {
        if (Jerk is not { } jerk)
        {
            return point;
        }

        SKPoint shove = jerk.SliceShove(slice);
        return new SKPoint((float)(point.X + (shove.X * Unit)), (float)(point.Y - (shove.Y * Unit)));
    }

    /// <summary>Gets a slice's shove in scene coordinates.</summary>
    /// <param name="slice">The slice.</param>
    /// <returns>The shove, or none.</returns>
    internal SKPoint Shove(int slice) => Jerk is { } jerk ? jerk.SliceShove(slice) : SKPoint.Empty;

    private double X(SKPoint point) => (point.X - Centre.X) / Unit;

    private double Y(SKPoint point) => (Centre.Y - point.Y) / Unit;
}
