// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// What one presented frame shows, decided by the core: the orb scene, where the 1024 by 768 scene lands in the window's
/// pixels (aspect-fitted), the visible part of the last page frame, and the visible part of the last popup frame with its
/// rectangle in the scene. The window only draws it.
/// </summary>
/// <param name="Scene">The orb scene drawn under the page.</param>
/// <param name="SceneDestination">The scene's aspect-fitted rectangle in the window's pixels.</param>
/// <param name="PageSource">The visible rectangle of the last imported page frame, or <see langword="null"/> before the first.</param>
/// <param name="PopupSource">The visible rectangle of the last popup frame while the popup is shown, otherwise <see langword="null"/>.</param>
/// <param name="PopupDestination">The popup's rectangle in scene coordinates.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SceneLayout(OrbScene Scene, SKRect SceneDestination, SKRect? PageSource, SKRect? PopupSource, SKRect PopupDestination, IReadOnlyList<Spike.EmbeddedDraw>? Embedded = null)
{
    /// <summary>Maps the canvas's following drawing from the scene's logical coordinates onto <see cref="SceneDestination"/>.</summary>
    /// <param name="canvas">The window-sized canvas.</param>
    internal void MapScene(SKCanvas canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        canvas.Translate(SceneDestination.Left, SceneDestination.Top);
        canvas.Scale(SceneDestination.Width / OrbScene.Width, SceneDestination.Height / OrbScene.Height);
    }
}
