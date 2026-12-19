// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// Draws a browser layer's picture into the composed scene (<see cref="SceneLayout.Compose"/>), implemented by each OS's
/// desktop window, which holds its layers' GPU pictures; the pictures never leave the OS's assembly.
/// </summary>
public interface ILayerPainter
{
    /// <summary>Draws the visible part of a layer's picture at its rectangle in the scene.</summary>
    /// <param name="canvas">The canvas, in scene coordinates (<see cref="SceneLayout.MapScene"/>).</param>
    /// <param name="layer">The layer drawn.</param>
    /// <param name="source">The layer's picture on screen and its visible rectangle.</param>
    /// <param name="destination">The picture's rectangle in scene coordinates.</param>
    void DrawLayer(SKCanvas canvas, SceneLayer layer, PictureSource source, SKRect destination);
}
