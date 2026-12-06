// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// What one presented frame shows, decided by the core: the scene (the page's viewport in points, which the page covers
/// one CSS pixel to one point), the composition it is drawn into (its pixels, which a recording records), the window's
/// drawable the composition is shown fitted into, the orb's slot and look, the visible part of the last page frame, and the
/// visible part of the last popup frame with its rectangle in the scene. When the scene follows the window, the composition
/// is the window's drawable and the fit is 1:1; with a fixed recording size, the composition is that size and the window
/// shows it scaled with bars of the scene's ground. The window only draws it, at the sizes the layout carries, so a frame is
/// drawn without asking the window for its size.
/// </summary>
/// <param name="Scene">The orb drawn under the page.</param>
/// <param name="SceneSize">The scene's size in points: the page's viewport.</param>
/// <param name="SceneDestination">The scene's rectangle in the composition's pixels: the whole composition.</param>
/// <param name="WindowSize">The window's drawable size in pixels, which the composition is fitted into.</param>
/// <param name="OrbSlot">The orb's slot in the scene, or <see langword="null"/> when the scene has no room for one.</param>
/// <param name="PageSource">The page picture on screen and its visible rectangle, or <see langword="null"/> before the first.</param>
/// <param name="PopupSource">The popup picture on screen and its visible rectangle while the popup is shown, otherwise <see langword="null"/>.</param>
/// <param name="PopupDestination">The popup's rectangle in scene coordinates.</param>
/// <param name="Pose">What the orb plays in this frame: its look and its stored motion.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SceneLayout(OrbScene Scene, SKSizeI SceneSize, SKRect SceneDestination, SKSizeI WindowSize, SKRect? OrbSlot, PictureSource? PageSource, PictureSource? PopupSource, SKRect PopupDestination, OrbPose Pose)
{
    /// <summary>Gets how the orb looks in this frame.</summary>
    internal OrbLook Look => Pose.Look;

    /// <summary>Gets the composition's size in pixels, which the scene covers and a recording records.</summary>
    internal SKSizeI PixelSize => new((int)SceneDestination.Width, (int)SceneDestination.Height);

    /// <summary>
    /// Gets where the composition lands in the window's drawable: fitted without changing its shape and centred, the whole
    /// drawable when the two are the same size.
    /// </summary>
    internal SKRect WindowDestination => OrbScene.AspectFit(SceneDestination.Width, SceneDestination.Height, WindowSize.Width, WindowSize.Height);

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
