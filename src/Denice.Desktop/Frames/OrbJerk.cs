// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// One frame of a Degraded jerk path, as ring.html draws it (decided: "New angle each burst" at "Light (0.35)"): the orb,
/// as seen, is cut into parallel slices at a new angle and thickness for each path, and some slices are shoved along that
/// angle, each shove dying away quickly. The base design shoves 3 times a second, one shove for each 20-frame path (Tim:
/// "WE LIMITED all motion to 3 per seciond BY DESIGN"); the faster mode shoves at its pace. The shove is shaped by the path
/// so it is exactly 0 at both of its shared keyframes. Every point of the orb, the shell's and the core's, takes the same
/// shove. Positions are in the orb's units as seen from the camera: across from the orb's centre, up positive.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct OrbJerk
{
    // ring.html: the shove's light (0.35) and its multiplier; the base design's shoves a second.
    private const double Light = 0.35;
    private const double Strength = 3;
    private const double ShovesPerSecond = 3;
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
        double rate = ShovesPerSecond * pace;
        double shoves = Math.Round(rate * OrbDegraded.PathSeconds);
        Shoves = (int)shoves;
        double tick = Math.Floor(progress * shoves);
        double age = ((progress * shoves) - tick) / shoves * OrbDegraded.PathSeconds;
        double gain = Math.Exp(-age * rate * DieAway);
        _offset = Unit((seed * 31.7) + (tick * 7.3) + 0.19, 8) * _thickness;
        _pick = (seed * 31.7) + (tick * 7.3);
        _size = Light * Strength * gain * Math.Sin(Math.PI * progress);
    }

    /// <summary>Gets the shoves in the jerk's 20-frame path.</summary>
    internal int Shoves { get; }

    /// <summary>Gets the jerk of a Degraded look's path, or <see langword="null"/> when no path jerks.</summary>
    /// <param name="look">The look.</param>
    /// <param name="pace">How many times faster than the base design the shoves come: 1 in the base design.</param>
    /// <returns>The jerk.</returns>
    internal static OrbJerk? Of(in OrbDegradedLook look, double pace) => look.Jerking ? new OrbJerk(look.Path, look.Progress, pace) : null;

    /// <summary>Gets how far a point is shoved, along the path's angle, in the orb's units.</summary>
    /// <param name="x">The point across from the orb's centre, in the orb's units.</param>
    /// <param name="y">The point up from the orb's centre, in the orb's units.</param>
    /// <returns>The shove, in the orb's units, up positive.</returns>
    internal SKPoint Shove(double x, double y)
    {
        double slice = Math.Floor(((x * _acrossX) + (y * _acrossY) + _offset) / _thickness);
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
