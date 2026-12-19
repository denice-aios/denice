// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>Where a 2D base lies: on its own plane, or wrapped onto a sphere (the planet's geographic shapes).</summary>
internal enum ShapeSurface
{
    /// <summary>On its plane: x across, y up, in the object's units.</summary>
    Plane = 0,

    /// <summary>On a sphere of the object's size: x is longitude and y latitude, in degrees.</summary>
    Sphere = 1,
}
