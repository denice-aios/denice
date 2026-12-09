// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>What an object is made of (<see cref="ShapeMaterial"/>). Every material takes any level of transparency.</summary>
internal enum ShapeMaterialKind
{
    /// <summary>Light: it adds its light to what is behind it.</summary>
    Glow = 0,

    /// <summary>A solid surface, shaded by how it faces the viewer, over what is behind it.</summary>
    Solid = 1,

    /// <summary>Glass: a faint body with bright edges, over what is behind it.</summary>
    Glass = 2,

    /// <summary>Wire: only its outlines and edges, as lines of light.</summary>
    Wire = 3,
}
