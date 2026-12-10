// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The base of an object of the scene (Tim: "every 3D shape is a 2D shape plus one way of giving it depth"): a point (0D), a
/// path (1D) or a 2D outline. Any of them may be given depth (<see cref="ShapeDepth"/>) and every one has a material
/// (<see cref="ShapeMaterial"/>). A new shape is data of one of these kinds, never new code.
/// </summary>
internal enum ShapeKind
{
    /// <summary>A point: a spot of light or a dot, 0D.</summary>
    Point = 0,

    /// <summary>A path that is straight: a line through its points.</summary>
    Line = 1,

    /// <summary>A path that is curved, with handles: SVG path data, open.</summary>
    Curve = 2,

    /// <summary>A path able to move: its points are moved each frame by its motion (the fog's strings).</summary>
    String = 3,

    /// <summary>A 2D outline: a circle of a radius.</summary>
    Circle = 4,

    /// <summary>A 2D outline: a rectangle of a width and a height.</summary>
    Rectangle = 5,

    /// <summary>A 2D outline: a polygon through its corners.</summary>
    Polygon = 6,

    /// <summary>A 2D outline: closed curves with handles, SVG path data.</summary>
    CurveOutline = 7,

    /// <summary>A 2D outline: a symbol's art, SVG path data of several closed curves, its holes by the even-odd rule.</summary>
    Symbol = 8,
}
