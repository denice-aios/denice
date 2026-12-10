// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;

namespace Denice.Desktop.Frames;

/// <summary>
/// One object of the scene: a base (<see cref="ShapeBase"/>: a point, a path or a 2D outline), one way of giving it depth
/// (<see cref="ShapeDepth"/>), its material (<see cref="ShapeMaterial"/>, at any level of transparency), where it stands
/// (<see cref="ShapePlacement"/>: 3D position, facing and size), whether a 2D object faces the viewer or turns in space,
/// and its movement abilities (<see cref="ShapeMoves"/>). Its rings at each placement of its depth are worked out once,
/// so a frame only turns and projects them. Tim: "every 3D shape is a 2D shape plus one way of giving it depth".
/// </summary>
internal sealed class ShapeObject
{
    private readonly Vector3[][][] _rings;

    /// <summary>Initializes a new instance of the <see cref="ShapeObject"/> class.</summary>
    /// <param name="name">Its name, from its data.</param>
    /// <param name="shapeBase">Its base.</param>
    /// <param name="depth">Its depth.</param>
    /// <param name="material">Its material.</param>
    /// <param name="placement">Where it stands.</param>
    /// <param name="facing">Whether it faces the viewer or turns in space.</param>
    /// <param name="moves">Its movement abilities.</param>
    internal ShapeObject(string name, ShapeBase shapeBase, ShapeDepth depth, ShapeMaterial material, ShapePlacement placement, ShapeFacing facing, ShapeMoves moves)
    {
        ArgumentNullException.ThrowIfNull(shapeBase);
        Name = name;
        Base = shapeBase;
        Depth = depth;
        Material = material;
        Placement = placement;
        Facing = facing;
        Moves = moves;
        Placements = depth.Placements();
        _rings = [.. Placements.Select(at => shapeBase.Rings.Select(ring => ring.Select(point => Vector3.Transform(OnSurface(shapeBase.Surface, point), at)).ToArray()).ToArray())];
        bool faced = shapeBase.Closed && shapeBase.Surface == ShapeSurface.Plane && !depth.Closes;
        int[] ends = Placements.Length > 1 ? [0, Placements.Length - 1] : [0];
        Faces = faced ? ends : [];
    }

    /// <summary>Gets its name.</summary>
    internal string Name { get; }

    /// <summary>Gets its base.</summary>
    internal ShapeBase Base { get; }

    /// <summary>Gets its depth.</summary>
    internal ShapeDepth Depth { get; }

    /// <summary>Gets its material.</summary>
    internal ShapeMaterial Material { get; }

    /// <summary>Gets where it stands.</summary>
    internal ShapePlacement Placement { get; }

    /// <summary>Gets whether it faces the viewer or turns in space.</summary>
    internal ShapeFacing Facing { get; }

    /// <summary>Gets its movement abilities.</summary>
    internal ShapeMoves Moves { get; }

    /// <summary>Gets its base's plane placed by its depth, front to back (<see cref="ShapeDepth.Placements"/>).</summary>
    internal Matrix4x4[] Placements { get; }

    /// <summary>Gets the placements that are its faces: a closed outline's first and last, unless its depth closes on itself.</summary>
    internal int[] Faces { get; }

    /// <summary>Gets a ring of its base at one of its placements, in its own units.</summary>
    /// <param name="placement">The placement.</param>
    /// <param name="ring">The base's ring.</param>
    /// <returns>The ring's points.</returns>
    internal ReadOnlySpan<Vector3> Ring(int placement, int ring) => _rings[placement][ring];

    /// <summary>Gets the same object made of another material: the same at another opacity, say.</summary>
    /// <param name="material">The material.</param>
    /// <returns>The object.</returns>
    internal ShapeObject With(ShapeMaterial material) => new(Name, Base, Depth, material, Placement, Facing, Moves);

    /// <summary>A base's point where it lies: on its plane, or wrapped onto the unit sphere (longitude, latitude in degrees).</summary>
    private static Vector3 OnSurface(ShapeSurface surface, Vector2 point)
    {
        if (surface == ShapeSurface.Plane)
        {
            return new Vector3(point, 0);
        }

        (float sinLon, float cosLon) = MathF.SinCos(point.X * MathF.PI / 180);
        (float sinLat, float cosLat) = MathF.SinCos(point.Y * MathF.PI / 180);
        return new Vector3(cosLat * sinLon, sinLat, cosLat * cosLon);
    }
}
