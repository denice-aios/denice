// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The decided planet orb (orb-planet.html) on every OS: the fog's flow is the same at a tick of the frame clock however
/// it got there, so the same run draws the same frames; its particles leave the core and are taken in at the crust; the
/// crust turns once every 25 s and the fog once every 38 s; the base design keeps each particle's sudden changes to 3 a
/// second while the faster mode may change more often; Degraded's amber and jerk reach the fog and the feeding heart as
/// they reach the crust; and a ribbon's width and light change along it.
/// </summary>
public sealed class OrbPlanetTests
{
    private const int Second = OrbOpening.FramesPerSecond;
    private static readonly SKRect Slot = SKRect.Create(10, 10, 280, 280);

    [Fact]
    public void TheFlowAtATickIsTheSameSteppedFrameByFrameOrRebuiltAtOnce()
    {
        OrbFlow stepped = OrbFlow.Create();
        for (long tick = 0; tick <= 7 * Second; tick++)
        {
            stepped.MoveToTick(tick, faster: false);
        }

        OrbFlow jumped = OrbFlow.Create();
        jumped.MoveToTick(7 * Second, faster: false);
        OrbFlow back = OrbFlow.Create();
        back.MoveToTick(20 * Second, faster: false);
        back.MoveToTick(7 * Second, faster: false);

        foreach (OrbFlow other in new[] { jumped, back })
        {
            other.Head.Should().Be(stepped.Head);
            other.Places.ToArray().Should().Equal(stepped.Places.ToArray(), "every particle's kept places come from the seed, its life and the tick");
            Enumerable.Range(0, OrbFlow.Count).Select(other.Alive).Should().Equal(Enumerable.Range(0, OrbFlow.Count).Select(stepped.Alive));
            Landings(other).Should().Equal(Landings(stepped), "the crust is fed by the same landings");
        }

        stepped.Drive().Should().Be(jumped.Drive(), "the heart's push is a function of the clock's time");
    }

    [Fact]
    public void TheSameClockDrawsTheSameFrameHoweverTheFramesBeforeItWent()
    {
        using OrbScene everyFrame = Scene();
        using OrbScene lastFrame = Scene();
        for (int frame = 0; frame <= 2 * Second; frame++)
        {
            using SKBitmap drawn = Draw(everyFrame, (double)frame / Second, OrbPose.AtRest(OrbLook.Idle));
        }

        using SKBitmap drawnEveryFrame = Draw(everyFrame, 2, OrbPose.AtRest(OrbLook.Idle));
        using SKBitmap drawnOnce = Draw(lastFrame, 2, OrbPose.AtRest(OrbLook.Idle));

        drawnOnce.Pixels.Should().Equal(drawnEveryFrame.Pixels, "the fog and the crust come from the seeds and the frame clock alone");
    }

    [Fact]
    public void EveryParticleLeavesTheCoreAndIsTakenInAtTheCrust()
    {
        OrbFlow flow = OrbFlow.Create();
        flow.MoveToTick(0, faster: false);
        bool[] wasAlive = [.. Enumerable.Range(0, OrbFlow.Count).Select(flow.Alive)];
        long[] bornAt = new long[OrbFlow.Count];
        Array.Fill(bornAt, -1);
        int births = 0;
        int landings = 0;
        Span<double> landed = stackalloc double[3];
        for (long tick = 1; tick <= 12 * Second; tick++)
        {
            flow.MoveToTick(tick, faster: false);
            for (int particle = 0; particle < OrbFlow.Count; particle++)
            {
                bool alive = flow.Alive(particle);
                if (alive && !wasAlive[particle])
                {
                    flow.Age(particle).Should().Be(0);
                    flow.Radius(particle).Should().BeInRange(0.2, 1, "the flow is born at the very centre (the feeding heart)");
                    bornAt[particle] = tick;
                    births++;
                }
                else if (!alive && wasAlive[particle])
                {
                    flow.Landed(particle, landed, out long at).Should().BeTrue();
                    at.Should().Be(tick);
                    flow.Radius(particle).Should().BeGreaterThanOrEqualTo(OrbFlow.Taken, "the crust takes it in only when it reaches the crust");
                    if (bornAt[particle] >= 0)
                    {
                        ((tick - bornAt[particle]) / (double)Second).Should().BeInRange(2.4, 4.8, "core to crust takes about 2.5 to 4.5 seconds");
                    }

                    landings++;
                }

                wasAlive[particle] = alive;
            }
        }

        births.Should().BeGreaterThan(8000, "4,000 particles flow out again and again");
        landings.Should().BeGreaterThan(8000);
    }

    [Fact]
    public void TheCrustTurnsOnceIn25SecondsAndTheFogOnceIn38()
    {
        using OrbScene scene = Scene();
        foreach ((bool fog, double turn) in new[] { (false, OrbScene.CrustTurnSeconds), (true, OrbScene.FogTurnSeconds) })
        {
            SKPoint start = scene.PlaceOnPlanet(Slot, 3, fog, 20, 5, 0);
            Distance(scene.PlaceOnPlanet(Slot, 3 + turn, fog, 20, 5, 0), start).Should().BeLessThan(0.01f, "one whole turn brings it back");
            Distance(scene.PlaceOnPlanet(Slot, 3 + (turn / 2), fog, 20, 5, 0), start).Should().BeGreaterThan(50, "half a turn takes it round the far side");
        }

        OrbScene.CrustTurnSeconds.Should().Be(25, "Tim: \"LOOK the spin shoudl be about 25s / revolution.\"");
        OrbScene.FogTurnSeconds.Should().Be(38);
    }

    [Fact]
    public void TheBaseDesignChangesEachParticleAtMost3TimesASecondAndTheFasterModeMore()
    {
        MostChangesInASecond(faster: false).Should().BeLessThanOrEqualTo(3, "the base design keeps every motion to 3 a second");
        MostChangesInASecond(faster: true).Should().BeGreaterThan(3, "the faster mode, Reduce Motion off, changes at the design's own moments");
    }

    [Fact]
    public void DegradedTurnsTheFogAndTheHeartAmberAndJerksThemWithTheCrust()
    {
        using OrbScene scene = Scene();
        OrbPose idle = OrbPose.AtRest(OrbLook.Idle);
        using SKBitmap normal = Draw(scene, 5, idle);
        using SKBitmap amber = Draw(scene, 5, idle with { Degraded = new OrbDegradedLook(1, 0, 0) });

        // A jerk whose slice through the centre is shoved, so the heart moves with it.
        long path = Enumerable.Range(1, 64).First(at => OrbJerk.Of(new OrbDegradedLook(0, at, 0.5), 1)!.Value.Shove(0, 0) != SKPoint.Empty);
        using SKBitmap jerked = Draw(scene, 5, idle with { Degraded = new OrbDegradedLook(0, path, 0.5) });

        // The heart: within 4% of the slot's width of its centre; the fog: a tenth to a quarter out; the crust's edge, a third.
        Amber(normal, 0, 0.04).Should().Be(0);
        Amber(amber, 0, 0.04).Should().BeGreaterThan(20, "the feeding heart is the fog's own ribbons, and it turns amber with them");
        Amber(amber, 0.1, 0.25).Should().BeGreaterThan(500, "the fog turns amber");
        Amber(amber, 0.3, 0.34).Should().BeGreaterThan(50, "the crust turns amber");
        Changed(normal, jerked, 0.1, 0.25).Should().BeGreaterThan(200, "the jerk's slices shove the fog's ribbons as they shove the crust");
        Changed(normal, jerked, 0, 0.04).Should().BeGreaterThan(0, "and the heart's");
    }

    [Fact]
    public void ARibbonsWidthAndLightChangeAlongIt()
    {
        OrbLines ribbons = OrbLines.Create(2, 3);
        ribbons.Add([new SKPoint(10, 20), new SKPoint(50, 20), new SKPoint(90, 20)], [1, 4, 8], [SKColors.White, SKColors.White.WithAlpha(128), SKColors.White]);
        Action wrong = () => ribbons.Add([new SKPoint(0, 0), new SKPoint(1, 1), new SKPoint(2, 2), new SKPoint(3, 3)], [1, 1, 1, 1], [SKColors.White, SKColors.White, SKColors.White, SKColors.White]);
        wrong.Should().Throw<ArgumentException>();
        using SKSurface target = SKSurface.Create(new SKImageInfo(100, 40, SKColorType.Bgra8888, SKAlphaType.Premul));
        target.Canvas.Clear(SKColors.Black);
        using var paint = new SKPaint { BlendMode = SKBlendMode.Plus };
        ribbons.Draw(target.Canvas, paint);

        using SKImage image = target.Snapshot();
        using SKBitmap pixels = SKBitmap.FromImage(image);
        pixels.GetPixel(88, 25).Red.Should().BeGreaterThan(0, "the ribbon is 8 wide at its end");
        pixels.GetPixel(12, 25).Should().Be(SKColors.Black, "and 1 wide at its start");
        pixels.GetPixel(50, 20).Red.Should().BeLessThan(pixels.GetPixel(88, 20).Red, "its light is dimmer where its colour is");
    }

    private static OrbScene Scene() =>
        OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul)));

    private static SKBitmap Draw(OrbScene scene, double seconds, in OrbPose pose)
    {
        using SKSurface surface = SKSurface.Create(new SKImageInfo(300, 300, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Black);
        scene.Draw(surface.Canvas, seconds, Slot, pose);
        using SKImage image = surface.Snapshot();
        return SKBitmap.FromImage(image);
    }

    private static float Distance(SKPoint a, SKPoint b) => SKPoint.Distance(a, b);

    // The pixels between two distances from the slot's centre, as shares of its width.
    private static IEnumerable<SKPointI> Ring(double from, double to)
    {
        for (int y = 0; y < 300; y++)
        {
            for (int x = 0; x < 300; x++)
            {
                double away = Math.Sqrt(Math.Pow(x - Slot.MidX, 2) + Math.Pow(y - Slot.MidY, 2)) / Slot.Width;
                if (away >= from && away < to)
                {
                    yield return new SKPointI(x, y);
                }
            }
        }
    }

    private static int Amber(SKBitmap pixels, double from, double to) =>
        Ring(from, to).Count(at => pixels.GetPixel(at.X, at.Y) is var c && c.Red > c.Blue + 20);

    private static int Changed(SKBitmap before, SKBitmap after, double from, double to) =>
        Ring(from, to).Count(at => before.GetPixel(at.X, at.Y) != after.GetPixel(at.X, at.Y));

    private static long[] Landings(OrbFlow flow)
    {
        Span<double> direction = stackalloc double[3];
        long[] ticks = new long[OrbFlow.Count];
        for (int particle = 0; particle < OrbFlow.Count; particle++)
        {
            ticks[particle] = flow.Landed(particle, direction, out long tick) ? tick : -1;
        }

        return ticks;
    }

    // The most sudden changes any particle makes in any one second of 8 seconds of flow.
    private static long MostChangesInASecond(bool faster)
    {
        OrbFlow flow = OrbFlow.Create();
        const int ticks = 8 * Second;
        long[][] changes = [.. Enumerable.Range(0, ticks + 1).Select(_ => new long[OrbFlow.Count])];
        for (int tick = 0; tick <= ticks; tick++)
        {
            flow.MoveToTick(tick, faster);
            for (int particle = 0; particle < OrbFlow.Count; particle++)
            {
                changes[tick][particle] = flow.Changes(particle);
            }
        }

        long most = 0;
        for (int tick = Second; tick <= ticks; tick++)
        {
            for (int particle = 0; particle < OrbFlow.Count; particle++)
            {
                most = Math.Max(most, changes[tick][particle] - changes[tick - Second][particle]);
            }
        }

        return most;
    }
}
