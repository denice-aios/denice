// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// What one presented frame shows, decided by the core: the scene (the window's content in points, which the page covers
/// one CSS pixel to one point), where it lands in the window's pixels, the orb's slot and look, the visible part of the
/// last page frame, and the visible part of the last popup frame with its rectangle in the scene. The window only draws it,
/// at the drawable size the layout carries, so a frame is drawn without asking the window for its size.
/// </summary>
/// <param name="Scene">The orb drawn under the page.</param>
/// <param name="SceneSize">The scene's size in points: the window's content, the page's viewport.</param>
/// <param name="SceneDestination">The scene's rectangle in the window's pixels: the whole drawable.</param>
/// <param name="OrbSlot">The orb's slot in the scene, or <see langword="null"/> when the scene has no room for one.</param>
/// <param name="PageSource">The page picture on screen and its visible rectangle, or <see langword="null"/> before the first.</param>
/// <param name="PopupSource">The popup picture on screen and its visible rectangle while the popup is shown, otherwise <see langword="null"/>.</param>
/// <param name="PopupDestination">The popup's rectangle in scene coordinates.</param>
/// <param name="Pose">What the orb plays in this frame: its look and its stored motion.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SceneLayout(OrbScene Scene, SKSizeI SceneSize, SKRect SceneDestination, SKRect? OrbSlot, PictureSource? PageSource, PictureSource? PopupSource, SKRect PopupDestination, OrbPose Pose)
{
    /// <summary>Gets how the orb looks in this frame.</summary>
    internal OrbLook Look => Pose.Look;

    /// <summary>Gets the drawable's size in pixels, which the scene covers.</summary>
    internal SKSizeI PixelSize => new((int)SceneDestination.Width, (int)SceneDestination.Height);

    /// <summary>Gets the scene's bounds in scene coordinates, which the page covers.</summary>
    internal SKRect SceneBounds => SKRect.Create(SceneSize.Width, SceneSize.Height);

    /// <summary>Maps the canvas's following drawing from the scene's coordinates onto <see cref="SceneDestination"/>.</summary>
    /// <param name="canvas">The window-sized canvas.</param>
    internal void MapScene(SKCanvas canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        canvas.Translate(SceneDestination.Left, SceneDestination.Top);
        if (SceneSize.Width > 0 && SceneSize.Height > 0)
        {
            canvas.Scale(SceneDestination.Width / SceneSize.Width, SceneDestination.Height / SceneSize.Height);
        }
    }

    /// <summary>Draws the orb with its look in its slot, when it has one; the canvas is in scene coordinates.</summary>
    /// <param name="canvas">The canvas, mapped by <see cref="MapScene"/>.</param>
    /// <param name="seconds">The frame's time, which animates the orb.</param>
    internal void DrawOrb(SKCanvas canvas, double seconds)
    {
        if (OrbSlot is { } slot)
        {
            Scene.Draw(canvas, seconds, slot, Pose);
        }
    }
}
