// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>The scene's sizes and ground every OS window shares, and how a composed frame is shown fitted into a target.</summary>
public static class SceneDrawing
{
    /// <summary>The window's initial content width in points.</summary>
    public const int Width = 1024;

    /// <summary>The window's initial content height in points.</summary>
    public const int Height = 768;

    /// <summary>
    /// The window behind everything, on every OS and in every recording: the design's ground, <c>--dn-ground</c> (#050812)
    /// in components.css, which the page's own shell also draws.
    /// </summary>
    public static readonly SKColor Ground = new(0x05, 0x08, 0x12);

    /// <summary>
    /// Clears a target to the scene's ground and draws an image fitted into it (<see cref="OrbScene.AspectFit"/>): 1:1 when
    /// the sizes match, otherwise scaled with bars of the ground.
    /// </summary>
    /// <param name="canvas">The target's canvas.</param>
    /// <param name="image">The image, such as the composed frame.</param>
    /// <param name="width">The target's pixel width.</param>
    /// <param name="height">The target's pixel height.</param>
    /// <param name="sampling">How the image is sampled when it is scaled.</param>
    public static void DrawFitted(SKCanvas canvas, SKImage image, int width, int height, SKSamplingOptions sampling)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(image);
        canvas.Clear(Ground);
        canvas.DrawImage(image, OrbScene.AspectFit(image.Width, image.Height, width, height), sampling);
    }
}
