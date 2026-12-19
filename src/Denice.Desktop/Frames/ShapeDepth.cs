// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// The one way a base is given depth: none, extrude, taper, revolve or sweep. Each is the base's plane placed again and
/// again in the object's space (<see cref="Placements"/>): the base's outline at each placement is a ring, rings next to
/// each other are joined by the object's walls, and a closed outline's first and last placements are its faces (an
/// extruded coin's front and back), unless the depth closes on itself (a full revolution).
/// </summary>
/// <param name="Kind">The way.</param>
/// <param name="Amount">How deep, in the base's units: the extrusion's or taper's thickness; unused for revolve and sweep.</param>
/// <param name="Narrow">A taper's back face, as a share of its front.</param>
/// <param name="Steps">The placements a revolution is drawn through.</param>
/// <param name="Path">A sweep's path, in the object's units: the base is carried along it, facing along it.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ShapeDepth(ShapeDepthKind Kind, float Amount = 0, float Narrow = 1, int Steps = 24, Vector3[]? Path = null)
{
    /// <summary>Gets no depth.</summary>
    internal static ShapeDepth None => new(ShapeDepthKind.None);

    /// <summary>Gets a value indicating whether the depth closes on itself, so it has no faces: a revolution.</summary>
    internal bool Closes => Kind == ShapeDepthKind.Revolve;

    /// <summary>Gets an extrusion of a thickness.</summary>
    /// <param name="amount">The thickness.</param>
    /// <returns>The depth.</returns>
    internal static ShapeDepth Extrude(float amount) => new(ShapeDepthKind.Extrude, amount);

    /// <summary>
    /// Gets the base's plane placed in the object's space, front to back: each a transform of the base's points (x, y, 0).
    /// </summary>
    /// <returns>The placements: one for no depth, two for extrude and taper, a ring for revolve, one per path point for sweep.</returns>
    /// <exception cref="InvalidOperationException">A revolution has fewer than 3 steps or a sweep has fewer than 2 path points.</exception>
    internal Matrix4x4[] Placements()
    {
        float half = Amount / 2;
        switch (Kind)
        {
            case ShapeDepthKind.Extrude:
                return [Matrix4x4.CreateTranslation(0, 0, half), Matrix4x4.CreateTranslation(0, 0, -half)];
            case ShapeDepthKind.Taper:
                return [Matrix4x4.CreateTranslation(0, 0, half), Matrix4x4.CreateScale(Narrow, Narrow, 1) * Matrix4x4.CreateTranslation(0, 0, -half)];
            case ShapeDepthKind.Revolve:
                return Revolution(Steps);
            case ShapeDepthKind.Sweep:
                return Path is { Length: >= 2 } path ? Along(path) : throw new InvalidOperationException("A sweep has a path of at least 2 points.");
            default:
                return [Matrix4x4.Identity];
        }
    }

    /// <summary>The base turned about its upright axis, a step at a time, round to where it began.</summary>
    private static Matrix4x4[] Revolution(int steps) => steps >= 3
        ? [.. Enumerable.Range(0, steps + 1).Select(step => Matrix4x4.CreateRotationY(2 * MathF.PI * (step % steps) / steps))]
        : throw new InvalidOperationException("A revolution has at least 3 steps.");

    /// <summary>The base carried along a path: at each point, its plane across the path's way there.</summary>
    private static Matrix4x4[] Along(Vector3[] path)
    {
        var placements = new Matrix4x4[path.Length];
        for (int at = 0; at < path.Length; at++)
        {
            Vector3 way = Vector3.Normalize(path[Math.Min(path.Length - 1, at + 1)] - path[Math.Max(0, at - 1)]);
            Vector3 side = Vector3.Cross(Vector3.UnitY, way);
            side = side.LengthSquared() > 1e-6f ? Vector3.Normalize(side) : Vector3.UnitX;
            Vector3 up = Vector3.Cross(way, side);
            placements[at] = new Matrix4x4(side.X, side.Y, side.Z, 0, up.X, up.Y, up.Z, 0, way.X, way.Y, way.Z, 0, path[at].X, path[at].Y, path[at].Z, 1);
        }

        return placements;
    }
}
