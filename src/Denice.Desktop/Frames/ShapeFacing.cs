// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>How a 2D object stands in the scene.</summary>
internal enum ShapeFacing
{
    /// <summary>It always faces the viewer, wherever it is.</summary>
    Viewer = 0,

    /// <summary>It turns in space by its own facing and its turns.</summary>
    Space = 1,
}
