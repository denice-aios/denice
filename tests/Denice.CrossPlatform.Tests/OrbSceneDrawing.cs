// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>The orb's scene drawn on the CPU raster for the orb's tests: a 300 by 300 picture with the orb in its slot.</summary>
internal static class OrbSceneDrawing
{
    /// <summary>Gets the orb's slot in the picture.</summary>
    internal static SKRect Slot { get; } = SKRect.Create(10, 10, 280, 280);

    /// <summary>Creates a scene whose sprites live on the CPU raster.</summary>
    /// <returns>The scene.</returns>
    internal static OrbScene Scene() =>
        OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));

    /// <summary>Draws the scene at a time of the frame clock.</summary>
    /// <param name="scene">The scene.</param>
    /// <param name="seconds">The frame clock's time.</param>
    /// <param name="pose">The orb's pose.</param>
    /// <returns>The picture.</returns>
    internal static SKBitmap Draw(OrbScene scene, double seconds, in OrbPose pose)
    {
        using SKSurface surface = SKSurface.Create(new SKImageInfo(300, 300, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Black);
        scene.Draw(surface.Canvas, seconds, Slot, pose);
        using SKImage image = surface.Snapshot();
        return SKBitmap.FromImage(image);
    }
}
