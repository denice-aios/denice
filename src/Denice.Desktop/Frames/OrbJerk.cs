// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// One frame of a Degraded jerk path, as ring.html draws it (decided: "New angle each burst" at "Light (0.35)"): the orb,
/// as seen, is cut into parallel slices at a new angle and thickness for each path, and some slices are shoved along that
/// angle, each shove dying away quickly. Each shove starts at its full size at its moment, a sharp jump, and dies away
/// from there; the first comes a little into the path, and the last has died back to exactly 0 by the path's closing shared
/// keyframe, so the shove is 0 at both of its shared keyframes. Tim's motion rule is the switch (Tim: "My point was we
/// should design for the reduced limit, and allow a faster mode for people who are not affected by it."): with the OS
/// Reduce Motion setting on, the base design shoves once a 20-frame path, 3 times a second (Tim: "WE LIMITED all motion to
/// 3 per seciond BY DESIGN"); with it off, the faster mode shoves 3 times a path, as ring.html does (Tim: "That's it it's
/// all in all"). The size is the approved Light (0.35). Every point of the orb, the shell's and the core's, takes the same
/// shove. Positions are in the orb's units as seen from the camera: across from the orb's centre, up positive.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct OrbJerk
{
    // ring.html: the shove's light (0.35) and its multiplier; the shoves a 20-frame path in the base design and the faster mode.
    private const double Light = 0.35;
    private const double Strength = 3;
    private const int BaseShoves = 1;
    private const int FasterShoves = 3;

    // Where in its share of the path each shove lands, and the path's last share over which the last shove is taken to 0.
    private const double ShoveAt = 1.0 / 6;
    private const double Closing = 0.15;
    private const double DieAway = 3.2;
    private const double ThinnestSlice = 1.8;
    private const double ThickestSlice = 8;

    private readonly double _alongX;
    private readonly double _alongY;
    private readonly double _acrossX;
    private readonly double _acrossY;
    private readonly double _thickness;
    private readonly double _offset;
    private readonly double _pick;
    private readonly double _size;

    private OrbJerk(long path, double progress, double pace)
    {
        double seed = path;
        double degrees = (25 + (40 * Unit(seed + 0.53, 8))) * (Noise(seed + 0.91, 8) < 0 ? -1 : 1);
        (double sin, double cos) = Math.SinCos(degrees * Math.PI / 180);
        _alongX = cos;
        _alongY = sin;
        _acrossX = -sin;
        _acrossY = cos;
        _thickness = ThinnestSlice + ((ThickestSlice - ThinnestSlice) * Unit(seed + 0.71, 8));
        Shoves = pace > 1 ? FasterShoves : BaseShoves;
        double shoves = Shoves;
        double at = (progress * shoves) - ShoveAt;
        double tick = Math.Floor(at);
        double age = tick < 0 ? 0 : (at - tick) / shoves * OrbDegraded.PathSeconds;
        double gain = tick < 0 ? 0 : Math.Exp(-age * shoves / OrbDegraded.PathSeconds * DieAway);
        _offset = Unit((seed * 31.7) + (tick * 7.3) + 0.19, 8) * _thickness;
        _pick = (seed * 31.7) + (tick * 7.3);
        _size = Light * Strength * gain * OrbLook.Smooth((1 - progress) / Closing);
    }

    /// <summary>Gets the shoves in the jerk's 20-frame path.</summary>
    internal int Shoves { get; }

    /// <summary>Gets the jerk of a Degraded look's path, or <see langword="null"/> when no path jerks.</summary>
    /// <param name="look">The look.</param>
    /// <param name="pace">How many times faster than the base design the orb plays: 1 in the base design, more in the faster mode.</param>
    /// <returns>The jerk.</returns>
    internal static OrbJerk? Of(in OrbDegradedLook look, double pace) => look.Jerking ? new OrbJerk(look.Path, look.Progress, pace) : null;

    /// <summary>Gets how far a point is shoved, along the path's angle, in the orb's units.</summary>
    /// <param name="x">The point across from the orb's centre, in the orb's units.</param>
    /// <param name="y">The point up from the orb's centre, in the orb's units.</param>
    /// <returns>The shove, in the orb's units, up positive.</returns>
    internal SKPoint Shove(double x, double y) => SliceShove(Slice(x, y));

    /// <summary>Gets the slice a point lies in, counted across the path's angle.</summary>
    /// <param name="x">The point across from the orb's centre, in the orb's units.</param>
    /// <param name="y">The point up from the orb's centre, in the orb's units.</param>
    /// <returns>The slice.</returns>
    internal int Slice(double x, double y) => (int)Math.Floor(((x * _acrossX) + (y * _acrossY) + _offset) / _thickness);

    /// <summary>
    /// Gets one slice's band, as a shape drawn whole (<see cref="ShapePainter"/>) cuts itself by: the band's two edges are
    /// the lines across from the orb's centre at <paramref name="from"/> and <paramref name="to"/> along the slice's way.
    /// </summary>
    /// <param name="slice">The slice.</param>
    /// <param name="from">The band's near edge, in the orb's units along <paramref name="way"/>.</param>
    /// <param name="to">The band's far edge.</param>
    /// <param name="way">The unit way across the slices, in the orb's units, up positive.</param>
    /// <param name="along">The unit way along the slices, which every shove takes.</param>
    internal void Band(int slice, out double from, out double to, out SKPoint way, out SKPoint along)
    {
        from = (slice * _thickness) - _offset;
        to = from + _thickness;
        way = new SKPoint((float)_acrossX, (float)_acrossY);
        along = new SKPoint((float)_alongX, (float)_alongY);
    }

    /// <summary>Gets how far every point of a slice is shoved, along the path's angle, in the orb's units.</summary>
    /// <param name="slice">The slice.</param>
    /// <returns>The shove, in the orb's units, up positive; none for a slice left still.</returns>
    internal SKPoint SliceShove(int slice)
    {
        if (Unit((slice * 3.17) + _pick, 8.5) >= 0.4)
        {
            return SKPoint.Empty;
        }

        double r = Noise((slice * 5.91) + _pick + 0.3, 8.9);
        double shove = _size * (r < 0 ? -1 : 1) * (0.55 + (0.45 * Math.Abs(r)));
        return new SKPoint((float)(_alongX * shove), (float)(_alongY * shove));
    }

    // ring.html's hash noise, -1..1, and its 0..1 form.
    private static double Noise(double n, double seed)
    {
        double v = Math.Sin((n * 127.1) + (seed * 311.7)) * 43758.5453;
        return ((v - Math.Floor(v)) * 2) - 1;
    }

    private static double Unit(double n, double seed) => (Noise(n, seed) + 1) / 2;
}
