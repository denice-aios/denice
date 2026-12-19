// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>A browser layer of the composed scene, which a window draws from its own pictures (<see cref="ILayerPainter"/>).</summary>
public enum SceneLayer
{
    /// <summary>The page, which covers the whole scene.</summary>
    Page,

    /// <summary>The popup (a select list, for example), drawn over the page at its own rectangle.</summary>
    Popup,
}
