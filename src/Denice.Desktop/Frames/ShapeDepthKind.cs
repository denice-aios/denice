// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>The one way a base is given depth (<see cref="ShapeDepth"/>).</summary>
internal enum ShapeDepthKind
{
    /// <summary>No depth: the base as it is.</summary>
    None = 0,

    /// <summary>Pushed straight back: a front face, a back face and the edge between (a coin).</summary>
    Extrude = 1,

    /// <summary>Pushed back and narrowed: the back face smaller than the front.</summary>
    Taper = 2,

    /// <summary>Turned about the base's upright axis: a body of revolution.</summary>
    Revolve = 3,

    /// <summary>Carried along a path: a tube or a ribbon.</summary>
    Sweep = 4,
}
