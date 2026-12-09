// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// One frame of a Degraded jerk, as ring.html draws it (decided: "New angle each burst" at "Light (0.35)"): the orb, as
/// seen, is cut into parallel slices at a new angle and thickness for each shove, and some slices are shoved along that
/// angle. Tim's rate and length (Tim: "there can be 4 shoves a second (2 in reduced) but they must last .25 seconds or .5
/// seconds respectrively."): with the OS Reduce Motion setting on, a shove each half second; with it off, the faster
/// mode, one each quarter second. Each holds at its full size for its whole slot and the next replaces it at once, so from
/// the shared keyframe where Degraded goes in to the one where it has come out, the orb is always torn, jumping to a new
/// tear each slot; it is whole only before and after. The size is the approved Light (0.35). Every point of the orb, the
/// shell's and the core's, takes the same shove. Positions are in the orb's units as seen from the camera: across from the
/// orb's centre, up positive.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct OrbJerk
{
    /// <summary>The shoves a second with Reduce Motion on.</summary>
    internal const int BasePerSecond = 2;

    /// <summary>The shoves a second in the faster mode.</summary>
    internal const int FasterPerSecond = 4;

    // ring.html: the shove's light (0.35) and its multiplier.
    private const double Light = 0.35;
    private const double Strength = 3;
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

    private OrbJerk(in OrbDegradedLook look, double pace)
    {
        // The frames since Degraded went in, and the shove whose slot holds this frame.
        int every = OrbOpening.FramesPerSecond / (pace > 1 ? FasterPerSecond : BasePerSecond);
        double frame = (look.Since + Math.Clamp(look.Progress, 0, 1)) * OrbDegraded.PathFrames;
        long shove = (long)Math.Floor((frame / every) + 1e-9);
        Slot = shove;

        // Each shove its own angle, slices and shoved slices, seeded by the path Degraded went in on and the shove.
        double seed = ((look.Path - look.Since) * 97.0) + shove;
        double degrees = (25 + (40 * Unit(seed + 0.53, 8))) * (Noise(seed + 0.91, 8) < 0 ? -1 : 1);
        (double sin, double cos) = Math.SinCos(degrees * Math.PI / 180);
        _alongX = cos;
        _alongY = sin;
        _acrossX = -sin;
        _acrossY = cos;
        _thickness = ThinnestSlice + ((ThickestSlice - ThinnestSlice) * Unit(seed + 0.71, 8));
        _offset = Unit((seed * 31.7) + 0.19, 8) * _thickness;
        _pick = seed * 31.7;
        _size = look.ComingOut && look.Progress >= 1 ? 0 : Light * Strength;
    }

    /// <summary>Gets the shove playing, counted from 0 where Degraded went in.</summary>
    internal long Slot { get; }

    /// <summary>Gets a value indicating whether no slice is shoved in this frame, so the orb is whole and in its place.</summary>
    internal bool Still => _size <= 0;

    /// <summary>Gets the jerk of a Degraded look's path, or <see langword="null"/> when no path jerks.</summary>
    /// <param name="look">The look.</param>
    /// <param name="pace">How many times faster than the base design the orb plays: 1 in the base design, more in the faster mode.</param>
    /// <returns>The jerk.</returns>
    internal static OrbJerk? Of(in OrbDegradedLook look, double pace) => look.Jerking ? new OrbJerk(look, pace) : null;

    /// <summary>Gets how far a point is shoved, along the path's angle, in the orb's units.</summary>
    /// <param name="x">The point across from the orb's centre, in the orb's units.</param>
    /// <param name="y">The point up from the orb's centre, in the orb's units.</param>
    /// <returns>The shove, in the orb's units, up positive.</returns>
    internal SKPoint Shove(double x, double y) => SliceShove(Slice(x, y));

    /// <summary>Gets the slice a point lies in, counted across the path's angle.</summary>
    /// <param name="x">The point across from the orb's centre, in the orb's units.</param>
    /// <param name="y">The point up from the orb's centre, in the orb's units.</param>
    /// <returns>The slice.</returns>
    internal int Slice(double x, double y) => (int)Math.Floor(Across(x, y));

    /// <summary>Gets how far across the slices a point lies, counted in slices: its slice is the whole part.</summary>
    /// <param name="x">The point across from the orb's centre, in the orb's units.</param>
    /// <param name="y">The point up from the orb's centre, in the orb's units.</param>
    /// <returns>The slices across.</returns>
    internal double Across(double x, double y) => ((x * _acrossX) + (y * _acrossY) + _offset) / _thickness;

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
