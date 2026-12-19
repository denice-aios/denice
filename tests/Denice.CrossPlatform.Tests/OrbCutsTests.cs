// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The caps on how many times a Degraded jerk's slices cut one strip (<see cref="OrbScene.MostRibbonCuts"/>,
/// <see cref="OrbScene.MostLinkCuts"/>) are never reached by real Degraded frames: drawn across many jerks, each strip
/// takes fewer cuts than its cap, so the cap changes nothing a frame shows and only bounds each worker's room.
/// </summary>
public sealed class OrbCutsTests
{
    [Fact]
    public void RealDegradedFrames_CutEachStripFewerTimesThanItsCap()
    {
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)), 2);
        using SKSurface surface = SKSurface.Create(new SKImageInfo(420, 420, SKColorType.Bgra8888, SKAlphaType.Premul));
        for (long episode = 0; episode < 48; episode++)
        {
            for (int step = 0; step < 30; step++)
            {
                double seconds = step * 0.05;
                foreach (double fogTime in (double[])[3.0, 11.7])
                {
                    scene.Draw(surface.Canvas, fogTime + seconds, SKRect.Create(16, 16, 388, 388), OrbPose.AtRest(OrbLook.Idle) with { Degraded = new OrbDegradedLook(1, episode, seconds) });
                }
            }
        }

        scene.MostRibbonCutsTaken.Should().BePositive("the jerks cut the fog's ribbons").And.BeLessThan(OrbScene.MostRibbonCuts, "no real ribbon reaches its cap");
        scene.MostLinkCutsTaken.Should().BePositive("the jerks cut the crust's links").And.BeLessThan(OrbScene.MostLinkCuts, "no real link reaches its cap");
    }
}
