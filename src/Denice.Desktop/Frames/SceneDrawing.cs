// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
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

    /// <summary>The heading of a mandatory startup failure's message.</summary>
    internal const string StartupFailureHeading = "Denice couldn’t start";

    // TEMPORARY (#335, decided December 31, 2026, 4:01 PM): the message a mandatory startup failure shows in the lower left
    // while the window is open, the heading and the specific cause only, measured from the approved image at the window's
    // 1024 x 768 points. The Diagnostic Agent replaces this temporary message once brain connectivity is available.
    private const float FailureIconLeft = 51.5f;
    private const float FailureIconAbove = 78.5f;
    private const float FailureIconRadius = 9.75f;
    private const float FailureTextLeft = 77.5f;
    private const float FailureHeadingAbove = 71.5f;
    private const float FailureHeadingSize = 22.5f;
    private const float FailureCauseAbove = 43.75f;
    private const float FailureCauseSize = 17.5f;

    // The band the message clears to the ground first, so the page's own startup text there (its block at 40 px from the left
    // and bottom) never shows under or beside it.
    private const float FailureBandAbove = 104f;
    private const float FailureBandBelow = 24f;

    private static readonly SKColor FailureIcon = new(0xF0, 0x65, 0x6A);
    private static readonly SKColor FailureHeading = new(0xF2, 0xF4, 0xF7);
    private static readonly SKColor FailureCause = new(0xA9, 0xB1, 0xBF);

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

    /// <summary>
    /// Draws a mandatory startup failure's message in the scene's lower left: an alert mark, the heading and the specific
    /// cause, and nothing else there, over a band cleared to the ground. Temporary: see the constants above.
    /// </summary>
    /// <param name="canvas">The canvas, in scene coordinates.</param>
    /// <param name="scene">The scene's bounds.</param>
    /// <param name="cause">The specific cause, one sentence.</param>
    internal static void DrawStartupFailure(SKCanvas canvas, SKRect scene, string cause)
    {
        using (var ground = new SKPaint { Color = Ground })
        {
            canvas.DrawRect(SKRect.Create(scene.Left, scene.Bottom - FailureBandAbove, scene.Width, FailureBandAbove - FailureBandBelow), ground);
        }

        float iconX = scene.Left + FailureIconLeft;
        float iconY = scene.Bottom - FailureIconAbove;
        using var mark = new SKPaint { Color = FailureIcon, IsAntialias = true, IsStroke = true, StrokeWidth = 1.5f, StrokeCap = SKStrokeCap.Round };
        canvas.DrawCircle(iconX, iconY, FailureIconRadius, mark);
        mark.StrokeWidth = 1.75f;
        canvas.DrawLine(iconX, iconY - 5f, iconX, iconY + 1.25f, mark);
        mark.IsStroke = false;
        canvas.DrawCircle(iconX, iconY + 4.5f, 1.1f, mark);

        using var heading = new SKFont(OrbFonts.Face(OrbFont.NotoSans, OrbWeight.Bold), FailureHeadingSize) { Subpixel = true };
        using var headingPaint = new SKPaint { Color = FailureHeading, IsAntialias = true };
        canvas.DrawText(StartupFailureHeading, scene.Left + FailureTextLeft, scene.Bottom - FailureHeadingAbove, SKTextAlign.Left, heading, headingPaint);
        using var reason = new SKFont(OrbFonts.Face(OrbFont.NotoSans, OrbWeight.Regular), FailureCauseSize) { Subpixel = true };
        using var reasonPaint = new SKPaint { Color = FailureCause, IsAntialias = true };
        canvas.DrawText(cause, scene.Left + FailureTextLeft, scene.Bottom - FailureCauseAbove, SKTextAlign.Left, reason, reasonPaint);
    }
}
