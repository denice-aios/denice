// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Frames;
using Denice.Desktop.Settings;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The orb's cameras on every OS (<see cref="IOrbCameras"/>, <see cref="MainCamera"/>, <see cref="OrbCamera"/>): one camera
/// today, the main camera, locked at today's view (head-on, at <see cref="OrbScene.CameraZ"/>), which refuses to move, pan or
/// rotate; its zoom is a share of the original size that grows the orb's slot about its centre (200% doubles it); 100% is
/// today's slot exactly; the zoom stops where the slot fills the layout's orb area, in each of layout.js's modes, and the
/// run's output says so; a change of zoom is eased over its seconds and its task completes when reached; and the orb.zoom
/// setting, a percentage, is the zoom from the first frame, from which a change goes on.
/// </summary>
public sealed class OrbCameraTests : IDisposable
{
    // A window of 1344 x 760 points with no speech region, laid out by layout.js's compute (margin 16, gap 12, golden
    // 0.382, compactRatio 0.2, compactMin 160, compactMax 320, rail 96, orbHeight 0.36; orbIn: floor4(min(area width, area
    // height, 0.36 x 760)) = 272, centred in the area).
    private static readonly SKRect NoneArea = SKRect.Create(16, 16, 1312, 728);
    private static readonly SKRect NoneSlot = SKRect.Create(536, 244, 272, 272);

    private readonly RecordingConsole _console = new();
    private readonly TestLayer _layer;
    private readonly MainCamera _main = new();

    public OrbCameraTests()
    {
        var time = new FakeTimeProvider();
        _layer = TestLookup.Begin(Unfaked.Production).Use(_console.Console).Use(TestRunClock.Create(time)).Use(_main).Use<IOrbCameras>(new OrbCameras());
    }

    // Each of layout.js's modes at 1344 x 760, no speech: its orb area, its slot, and the zoom at which the slot fills the
    // area measured from the slot's centre.
    public static TheoryData<string, SKRect, SKRect, double> Modes() => new()
    {
        // none: the area is the window inside the margin; the slot is 364 from the top and bottom: 364 / 136.
        { "none", NoneArea, NoneSlot, 364.0 / 136 },

        // goldenRight: the left bar is 1312 - 12 - floor4(0.382 x 1300) = 804 wide; the slot 136 + 266 from its sides, 364 from top and bottom.
        { "goldenRight", SKRect.Create(16, 16, 804, 728), SKRect.Create(282, 244, 272, 272), 364.0 / 136 },

        // goldenLeft: the left bar is floor4(0.382 x 1300) = 496 wide; the slot's centre is 248 from its sides.
        { "goldenLeft", SKRect.Create(16, 16, 496, 728), SKRect.Create(128, 244, 272, 272), 248.0 / 136 },

        // compactLeft and compactBoth: the area is the orb's square, clamp(160, floor4(0.2 x 1344), 320) = 268.
        { "compactLeft", SKRect.Create(16, 16, 268, 268), SKRect.Create(16, 16, 268, 268), 1 },
        { "compactBoth", SKRect.Create(16, 16, 268, 268), SKRect.Create(16, 16, 268, 268), 1 },

        // full: the area is the 96-point rail square.
        { "full", SKRect.Create(16, 16, 96, 96), SKRect.Create(16, 16, 96, 96), 1 },
    };

    /// <inheritdoc />
    public void Dispose() => _layer.Dispose();

    [Fact]
    public void TheCamerasAreAList_TodayOnlyTheMainCamera_LockedAtTodaysHeadOnView()
    {
        ServiceLookup.Get<IOrbCameras>().Cameras.Should().Equal(_main.Camera);
        _main.Camera.Name.Should().Be("main");
        _main.Camera.Locked.Should().BeTrue();
        _main.Camera.Position.Should().Be(new Vector3(0, 0, (float)OrbScene.CameraZ), "today's camera sits head-on at CameraZ");
        _main.Camera.Rotation.Should().Be(Quaternion.Identity, "it faces the orb's centre");
    }

    [Theory]
    [InlineData(OrbCameraMotion.Move, "camera main is locked: it never moves")]
    [InlineData(OrbCameraMotion.Pan, "camera main is locked: it never pans")]
    [InlineData(OrbCameraMotion.Rotate, "camera main is locked: it never rotates")]
    public void ALockedCamera_RefusesEveryMotionInSpace(OrbCameraMotion motion, string reason)
    {
        _main.Camera.Refusal(motion).Should().Be(reason);
        (_main.Camera with { Locked = false }).Refusal(motion).Should().BeNull("a camera that is not locked may move");
    }

    [Fact]
    public void ZoomIsAShareOfTheOriginalSize_GrowingTheSlotAboutItsCentre()
    {
        MainCamera.Grow(NoneSlot, 2).Should().Be(SKRect.Create(400, 108, 544, 544), "200% is 2:1, about the slot's centre (672, 380)");
        MainCamera.Grow(NoneSlot, 1.5).Should().Be(SKRect.Create(468, 176, 408, 408));
        MainCamera.Grow(NoneSlot, 0.5).Should().Be(SKRect.Create(604, 312, 136, 136), "a zoom under 100% shrinks it");
    }

    [Fact]
    public void AtOneHundredPercent_TheOrbIsDrawnInTodaysSlotExactly_AndNothingIsWritten()
    {
        var odd = SKRect.Create(374.37f, 246.5f, 276.13f, 276.13f);

        MainCamera.Grow(odd, 1).Should().Be(odd);
        _main.View(0, NoneSlot, NoneArea).Should().Be(NoneSlot, "a run that never zooms shows today's view");
        _main.View(1, odd, NoneArea).Should().Be(odd);
        _console.Output.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void TheZoomStopsWhereTheOrbFillsItsArea_InEveryLayoutMode(string mode, SKRect area, SKRect slot, double fill)
    {
        _ = mode;
        MainCamera.Fill(slot, area).Should().BeApproximately(fill, 1e-9);
        _ = ServiceLookup.Get<IOrbCameras>().ZoomAsync(new OrbCameraZoom("main", 4, TimeSpan.Zero), CancellationToken.None);

        SKRect drawn = _main.View(0, slot, area);

        drawn.Should().Be(MainCamera.Grow(slot, fill));
        drawn.Left.Should().BeGreaterThanOrEqualTo(area.Left - 0.001f, "the orb is never clipped: it stays inside its area");
        drawn.Top.Should().BeGreaterThanOrEqualTo(area.Top - 0.001f);
        drawn.Right.Should().BeLessThanOrEqualTo(area.Right + 0.001f);
        drawn.Bottom.Should().BeLessThanOrEqualTo(area.Bottom + 0.001f);
        (drawn.MidX, drawn.MidY).Should().Be((slot.MidX, slot.MidY), "zoom grows the orb about its slot's centre");
    }

    [Fact]
    public void AZoomAskedBeyondTheFill_StopsThere_AndTheRunsOutputSaysSo_AgainWhenTheFillChanges()
    {
        SKRect golden = SKRect.Create(16, 16, 496, 728);
        SKRect goldenSlot = SKRect.Create(128, 244, 272, 272);
        _ = ServiceLookup.Get<IOrbCameras>().ZoomAsync(new OrbCameraZoom("main", 2, TimeSpan.Zero), CancellationToken.None);

        _main.View(0, NoneSlot, NoneArea).Should().Be(MainCamera.Grow(NoneSlot, 2), "200% fits the None area");
        _main.View(1, goldenSlot, golden).Should().Be(MainCamera.Grow(goldenSlot, 248.0 / 136), "Golden Left's bar holds it at the fill");
        _main.View(2, goldenSlot, golden);
        _main.View(3, NoneSlot, NoneArea).Should().Be(MainCamera.Grow(NoneSlot, 2), "the asked zoom is kept and shows again where it fits");

        Lines().Should().Equal(
            "orb camera=main zoom=200% ms=0",
            "orb camera=main zoom=200% held=182% reason=fills-orb-area ms=0",
            "orb camera=main zoom=200% ms=0");
    }

    [Fact]
    public async Task AZoomChange_IsEasedOverItsSeconds_FromWhereTheCameraIs_AndCompletesWhenReached()
    {
        Task zooming = ServiceLookup.Get<IOrbCameras>().ZoomAsync(new OrbCameraZoom("main", 2, TimeSpan.FromSeconds(2)), CancellationToken.None);

        _main.View(10, NoneSlot, NoneArea).Should().Be(NoneSlot, "the change starts at the frame that takes it");
        double half = _main.View(11, NoneSlot, NoneArea).Width / NoneSlot.Width;
        zooming.IsCompleted.Should().BeFalse();
        _main.View(12, NoneSlot, NoneArea).Should().Be(MainCamera.Grow(NoneSlot, 2));

        half.Should().BeApproximately(Math.Sqrt(2), 1e-4, "halfway in time the zoom is halfway, as a share: eased and even in scale");
        await zooming;
        Lines().Should().Equal("orb camera=main zoom=200% ms=0");
    }

    [Fact]
    public async Task TheOrbZoomSetting_IsTheZoomFromTheFirstFrame_AndACameraChangeGoesOnFromIt()
    {
        _layer.Settings(settings => settings.Override(OrbSettings.Zoom, 1.5));

        _main.View(0, NoneSlot, NoneArea).Should().Be(MainCamera.Grow(NoneSlot, 1.5), "the first frame is drawn at orb.zoom");
        Task zooming = ServiceLookup.Get<IOrbCameras>().ZoomAsync(new OrbCameraZoom("main", 3, TimeSpan.FromSeconds(2)), CancellationToken.None);
        _main.View(1, NoneSlot, NoneArea).Should().Be(MainCamera.Grow(NoneSlot, 1.5), "a change starts from the setting's zoom");
        double half = _main.View(2, NoneSlot, NoneArea).Width / NoneSlot.Width;
        _main.View(3, NoneSlot, NoneArea).Should().Be(MainCamera.Grow(NoneSlot, 364.0 / 136), "300% is held at the None area's fill");

        half.Should().BeApproximately(Math.Sqrt(1.5 * 3), 1e-4);
        await zooming;
        Lines().Should().Equal("orb camera=main zoom=150% ms=0", "orb camera=main zoom=300% held=267% reason=fills-orb-area ms=0");
    }

    [Theory]
    [InlineData("100%", 1.0)]
    [InlineData("200%", 2.0)]
    [InlineData("362.5%", 3.625)]
    public void TheOrbZoomSetting_IsAPercentageOfTheOriginalSize_ForOneRun_NeverSaved(string text, double share)
    {
        OrbSettings.Zoom.Parse(text).Should().Be(new Ok<object?>(share));
        OrbSettings.Zoom.Format(OrbSettings.Zoom.DefaultValue).Should().Be("100%");
        OrbSettings.Zoom.Storage.Should().Be(SettingStorage.None, "only the command line and a diagnostics script set it, for one run");
        OrbSettings.Zoom.AllowCLI.Should().BeTrue();
        OrbSettings.Zoom.Timing.Should().Be(SettingTiming.AtStartup);
        OrbSettings.Zoom.Parse("2").Should().BeOfType<Refused<object?>>();
        OrbSettings.Zoom.Parse("0%").Should().BeOfType<Refused<object?>>();
        OrbSettings.Zoom.Validate(0.0).Should().NotBeNull();
    }

    [Fact]
    public async Task AZoomTheOrbCannotTake_IsRefused()
    {
        Func<Task> other = () => ServiceLookup.Get<IOrbCameras>().ZoomAsync(new OrbCameraZoom("side", 2, TimeSpan.Zero), CancellationToken.None);
        Func<Task> none = () => ServiceLookup.Get<IOrbCameras>().ZoomAsync(new OrbCameraZoom("main", 0, TimeSpan.Zero), CancellationToken.None);

        await other.Should().ThrowAsync<ArgumentException>().WithMessage("The orb has no camera side.*");
        await none.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    private string[] Lines() =>
        [.. _console.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => line.StartsWith("orb camera=", StringComparison.Ordinal))];
}
