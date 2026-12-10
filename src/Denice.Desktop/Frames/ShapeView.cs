// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// How a frame sees its objects: the orb's centre in the scene, the camera's focal length and its distance from the
/// orb's centre, looking down -z, y up. A point in the orb's units (after its object's transform and its layer's turns)
/// shows at the centre plus the focal length over its distance from the camera; a plane's points show through one 3x3
/// transform (<see cref="Plane"/>), so a face is drawn whole, curves and holes and all.
/// </summary>
/// <param name="Centre">The orb's centre in the scene.</param>
/// <param name="Focal">The camera's focal length, in points.</param>
/// <param name="CameraZ">The camera's distance from the orb's centre.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ShapeView(SKPoint Centre, double Focal, double CameraZ)
{
    /// <summary>Gets the points one of the orb's units covers, as seen at the orb's centre.</summary>
    internal double Unit => Focal / CameraZ;

    /// <summary>
    /// Gets the Degraded jerk's slices tearing the frame, as this view shows them, worked out once for the frame
    /// (<see cref="OrbSlices.Worked"/>); none by default.
    /// </summary>
    internal OrbSlices Slices { get; init; }

    /// <summary>Shows a point of the orb.</summary>
    /// <param name="point">The point, in the orb's units.</param>
    /// <returns>Where it shows in the scene.</returns>
    internal SKPoint Project(Vector3 point)
    {
        double lens = Focal / (CameraZ - point.Z);
        return new SKPoint((float)(Centre.X + (point.X * lens)), (float)(Centre.Y - (point.Y * lens)));
    }

    /// <summary>
    /// Gets the transform that shows a plane of the orb: a point (u, v) of the plane, placed at origin + u * across + v * up
    /// in the orb's units, shows where this transform takes (u, v).
    /// </summary>
    /// <param name="place">The plane's placement in the orb's units: its rows are across, up, its normal and its origin.</param>
    /// <returns>The scene transform, with perspective.</returns>
    internal SKMatrix Plane(Matrix4x4 place)
    {
        double w = CameraZ - place.M43;
        double cx = Centre.X;
        double cy = Centre.Y;
        double f = Focal;
        return new SKMatrix(
            (float)((-cx * place.M13) + (f * place.M11)),
            (float)((-cx * place.M23) + (f * place.M21)),
            (float)((cx * w) + (f * place.M41)),
            (float)((-cy * place.M13) - (f * place.M12)),
            (float)((-cy * place.M23) - (f * place.M22)),
            (float)((cy * w) - (f * place.M42)),
            -place.M13,
            -place.M23,
            (float)w);
    }

    /// <summary>This view torn by a Degraded jerk.</summary>
    /// <param name="jerk">The jerk, or <see langword="null"/> for none.</param>
    /// <returns>The view, its slices those of the jerk.</returns>
    internal ShapeView TornBy(OrbJerk? jerk) => this with { Slices = new(jerk, Centre, Unit) };

    /// <summary>A shown point moved by the frame's Degraded jerk, if any.</summary>
    /// <param name="point">The shown point.</param>
    /// <returns>The point, shoved.</returns>
    internal SKPoint Jerked(SKPoint point) => Slices.Shoved(point);
}
