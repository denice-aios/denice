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
/// <param name="SceneSize">The scene's size in points: the page's viewport.</param>
/// <param name="SceneDestination">The scene's rectangle in the composition's pixels: the whole composition.</param>
/// <param name="WindowSize">The window's drawable size in pixels, which the composition is fitted into.</param>
/// <param name="OrbSlot">Where the orb is drawn in the scene: the layout's slot as the main camera shows it, grown about its centre by the camera's zoom (<see cref="MainCamera"/>), or <see langword="null"/> when the scene has no room for one.</param>
/// <param name="PageSource">The page picture on screen and its visible rectangle, or <see langword="null"/> before the first.</param>
/// <param name="PopupSource">The popup picture on screen and its visible rectangle while the popup is shown, otherwise <see langword="null"/>.</param>
/// <param name="PopupDestination">The popup's rectangle in scene coordinates.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct SceneLayout(SKSizeI SceneSize, SKRect SceneDestination, SKSizeI WindowSize, SKRect? OrbSlot, PictureSource? PageSource, PictureSource? PopupSource, SKRect PopupDestination)
{
    /// <summary>Initializes a new instance of the <see cref="SceneLayout"/> struct with the orb and what it plays.</summary>
    /// <param name="scene">The orb drawn under the page.</param>
    /// <param name="sceneSize">The scene's size in points: the page's viewport.</param>
    /// <param name="sceneDestination">The scene's rectangle in the composition's pixels: the whole composition.</param>
    /// <param name="windowSize">The window's drawable size in pixels, which the composition is fitted into.</param>
    /// <param name="orbSlot">Where the orb is drawn in the scene: the layout's slot as the main camera shows it, or <see langword="null"/> when the scene has no room for one.</param>
    /// <param name="pageSource">The page picture on screen and its visible rectangle, or <see langword="null"/> before the first.</param>
    /// <param name="popupSource">The popup picture on screen and its visible rectangle while the popup is shown, otherwise <see langword="null"/>.</param>
    /// <param name="popupDestination">The popup's rectangle in scene coordinates.</param>
    /// <param name="pose">What the orb plays in this frame: its look and its stored motion.</param>
    internal SceneLayout(OrbScene scene, SKSizeI sceneSize, SKRect sceneDestination, SKSizeI windowSize, SKRect? orbSlot, PictureSource? pageSource, PictureSource? popupSource, SKRect popupDestination, OrbPose pose)
        : this(sceneSize, sceneDestination, windowSize, orbSlot, pageSource, popupSource, popupDestination)
    {
        Scene = scene;
        Pose = pose;
    }

    /// <summary>Gets the composition's size in pixels, which the scene covers and a recording records.</summary>
    public SKSizeI PixelSize => new((int)SceneDestination.Width, (int)SceneDestination.Height);

    /// <summary>
    /// Gets where the composition lands in the window's drawable: fitted without changing its shape and centred, the whole
    /// drawable when the two are the same size.
    /// </summary>
    public SKRect WindowDestination => OrbScene.AspectFit(SceneDestination.Width, SceneDestination.Height, WindowSize.Width, WindowSize.Height);

    /// <summary>Gets the scene's bounds in scene coordinates, which the page covers.</summary>
    public SKRect SceneBounds => SKRect.Create(SceneSize.Width, SceneSize.Height);

    /// <summary>Gets the orb drawn under the page.</summary>
    internal OrbScene Scene { get; } = null!;

    /// <summary>Gets what the orb plays in this frame: its look and its stored motion.</summary>
    internal OrbPose Pose { get; }

    /// <summary>Gets how the orb looks in this frame.</summary>
    internal OrbLook Look => Pose.Look;

    /// <summary>
    /// Gets the specific cause of a mandatory startup failure, shown in the scene's lower left under its heading
    /// (<see cref="SceneDrawing.DrawStartupFailure"/>), or <see langword="null"/> for none.
    /// </summary>
    internal string? StartupFailure { get; init; }

    /// <summary>Maps the canvas's following drawing from the scene's coordinates onto <see cref="SceneDestination"/>.</summary>
    /// <param name="canvas">The window-sized canvas.</param>
    public void MapScene(SKCanvas canvas)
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
    public void DrawOrb(SKCanvas canvas, double seconds)
    {
        if (OrbSlot is { } slot)
        {
            Scene.Draw(canvas, seconds, slot, Pose);
        }
    }

    /// <summary>
    /// Composes the frame onto a canvas at the composition's pixel size: clears it to the ground, maps the scene, draws the
    /// orb in its slot, then the page over the scene and a shown popup, each through the window's own pictures, and last a
    /// mandatory startup failure's message, which needs no page frame.
    /// </summary>
    /// <param name="canvas">The composition's canvas, which this leaves mapped to the scene.</param>
    /// <param name="seconds">The frame's time, which animates the orb.</param>
    /// <param name="painter">The window, which draws its layers' pictures.</param>
    public void Compose(SKCanvas canvas, double seconds, ILayerPainter painter)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(painter);
        canvas.Clear(SceneDrawing.Ground);
        MapScene(canvas);
        DrawOrb(canvas, seconds);
        if (PageSource is { } page)
        {
            painter.DrawLayer(canvas, SceneLayer.Page, page, SceneBounds);
        }

        if (PopupSource is { } popup)
        {
            painter.DrawLayer(canvas, SceneLayer.Popup, popup, PopupDestination);
        }

        if (StartupFailure is { } cause)
        {
            SceneDrawing.DrawStartupFailure(canvas, SceneBounds, cause);
        }
    }
}
