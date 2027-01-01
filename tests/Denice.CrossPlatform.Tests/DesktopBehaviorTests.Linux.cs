// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Desktop;
using Denice.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux desktop's registration, and its window's own part against a GPU and an X11 window with no hardware, that need
/// no display or graphics device, run on every Linux test leg.
/// </summary>
public sealed class DesktopBehaviorTests
{
    [Fact]
    public void TheProductionDesktopIsTheSharedDesktopRun()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        ServiceLookup.Get<IPlatformDesktop>().Should().BeSameAs(ServiceLookup.Get<DesktopRun>());
    }

    [Fact]
    public void TheProductionDesktopGetsPageSpeechOnlyFromAnInstalledSpeechEngine_WhichShipsNone()
    {
        // Page speech is registered only when a speech engine is installed. None ships, so a production desktop has no
        // page speech and loads no speech extension. Only tests put a page speech on their layer.
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        LinuxSpeechEngines.Installed.Should().BeFalse();
        ServiceLookup.Get<IPageSpeech>().Should().BeSameAs(ServiceLookup.Get<NoPageSpeech>());
    }

    [Fact]
    public void ThePlaceholderSpeechEngine_IsRegisteredOnlyWhileNoEngineIsInstalled()
    {
        // NoSpeechEngine stands in for the engine DENICE does not ship yet, so DN0111 finds ISpeechEngine registered on
        // Linux. The day an engine is installed, production must register that engine instead: this fails while the
        // placeholder is still what the lookup hands out, so DN0111's silence can never hide a missing real engine.
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        bool placeholder = ServiceLookup.Get<ISpeechEngine>() is NoSpeechEngine;

        (LinuxSpeechEngines.Installed && placeholder).Should().BeFalse("an installed speech engine must be the registered ISpeechEngine, not the placeholder");
        placeholder.Should().Be(!LinuxSpeechEngines.Installed);
    }

    [Fact]
    public void TheWindowReportsTheContextsSizeRendererAndTitleAndReleasesItsContext()
    {
        var egl = new FakeEglGraphics();
        using TestLayer t = egl.Begin();
        LinuxDesktopWindow window = FakeEglGraphics.OpenWindow(t);

        window.IsOpen.Should().BeTrue();
        window.PixelSize.Should().Be(new SKSizeI(64, 48));
        window.Renderer.Should().Be(egl.Renderer);
        window.BeginIteration().Should().BeSameAs(NoIterationScope.Instance);
        window.ShowStatus("DENICE — Recording failed: disk full");
        egl.Window.Titles.Should().Equal("DENICE — Native GPU Prototype", "DENICE — Recording failed: disk full");
        window.Close();
        window.Close();

        egl.Window.Disposed.Should().BeTrue();
        egl.Window.Closed.Should().BeTrue();
        window.IsOpen.Should().BeFalse();
        window.ReleaseFailed.Should().BeFalse();
    }

    [Fact]
    public void EachFrameIsDrawnIntoThePresentationTextureAndOnlyAFrameForTheScreenIsSwapped()
    {
        var egl = new FakeEglGraphics();
        using TestLayer t = egl.Begin();
        using LinuxDesktopWindow window = FakeEglGraphics.OpenWindow(t);
        egl.Calls.Clear();

        FakeEglGraphics.Present(window, 0);
        FakeEglGraphics.Present(window, 0.1);

        egl.Calls.Should().ContainInOrder("CreateWindowTarget", "SwapBuffers");
        egl.Textures.Should().ContainSingle("the presentation texture is kept while the window's size holds");
        window.Presented.Width.Should().Be(64);
        egl.Calls.Clear();
        using OrbScene scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height)));
        SKSizeI size = window.PixelSize;
        window.Present(0.2, new SceneLayout(scene, size, SKRect.Create(size.Width, size.Height), size, CenteredOrbSlot.In(size), null, null, default, OrbPose.AtRest(OrbLook.Idle)), toScreen: false);
        egl.Calls.Should().NotContain("SwapBuffers", "a frame only recorded is not shown");
    }

    [Fact]
    public void BeforeAnyFrameNothingCanBeRecorded()
    {
        var egl = new FakeEglGraphics();
        using TestLayer t = egl.Begin();
        using LinuxDesktopWindow window = FakeEglGraphics.OpenWindow(t);
        window.StartRecording(new SKSizeI(64, 48));

        Action recorded = () => window.RecordedTexture();

        recorded.Should().Throw<InvalidOperationException>().WithMessage("No frame has been presented.");
    }

    [Fact]
    public void AFixedCompositionIsRecordedOneToOneAndShownFittedInTheWindow()
    {
        var egl = new FakeEglGraphics();
        using TestLayer t = egl.Begin();
        using LinuxDesktopWindow window = FakeEglGraphics.OpenWindow(t);
        var composition = new SKSizeI(128, 72);
        window.StartRecording(composition);

        FakeEglGraphics.Present(window, 1.5, composition);

        LinuxOwnedTexture recorded = window.RecordedTexture();
        recorded.Width.Should().Be(128, "the composition is recorded at its own size");
        recorded.Height.Should().Be(72);
        window.Presented.Width.Should().Be(128, "the frame is drawn at the composition's size, not the window's");
        window.Presented.Height.Should().Be(72);
        SKBitmap shown = egl.ShownFrame!;
        shown.Width.Should().Be(64, "the window's drawable keeps the window's size");
        shown.Height.Should().Be(48);
        shown.GetPixel(32, 2).Should().Be(SceneDrawing.Ground, "128x72 fits 64x48 as 64x36 from 6 pixels down, with bars of the ground");
        shown.GetPixel(32, 45).Should().Be(SceneDrawing.Ground);
        shown.GetPixel(32, 24).Should().NotBe(SceneDrawing.Ground, "the composition's centre, its orb, is the window's centre");
    }

    [Fact]
    public void WhileRecordingOneRecordingTextureAtTheEncodersSizeServesEveryCapture()
    {
        var egl = new FakeEglGraphics();
        using TestLayer t = egl.Begin();
        using LinuxDesktopWindow window = FakeEglGraphics.OpenWindow(t);
        window.StartRecording(new SKSizeI(32, 24));
        FakeEglGraphics.Present(window, 0);

        LinuxOwnedTexture first = window.RecordedTexture();
        FakeEglGraphics.Present(window, 0.1);
        LinuxOwnedTexture second = window.RecordedTexture();

        second.Should().BeSameAs(first);
        (first.Width, first.Height).Should().Be((32, 24));
        first.Should().NotBeSameAs(window.Presented, "the presentation texture is free for the next frame while CUDA copies");
        egl.Textures.Should().HaveCount(2);
    }

    [Fact]
    public void AFrameIsCompletedOnlyOnceItsFenceHasPassedAndFramesCompleteInOrder()
    {
        var egl = new FakeEglGraphics();
        using TestLayer t = egl.Begin();
        using LinuxDesktopWindow window = FakeEglGraphics.OpenWindow(t);
        window.BeginDrawing();
        egl.FencePoll = GlSyncWait.TimeoutExpired;

        window.SignalFrame(0);
        window.SignalFrame(1);

        window.CompletedFrames.Should().Be(0, "neither fence has passed");
        egl.Calls.Should().NotContain("Finish", "a frame's fence is polled, never waited on, while drawing");
        egl.FencePoll = GlSyncWait.AlreadySignaled;
        window.SignalFrame(2);
        window.CompletedFrames.Should().Be(3);
        egl.LiveFences.Should().BeEmpty("a passed fence is deleted");
    }

    [Fact]
    public void EndingDrawingCompletesEveryFrameAndClosingDeletesFencesStillQueued()
    {
        var egl = new FakeEglGraphics();
        using TestLayer t = egl.Begin();
        LinuxDesktopWindow window = FakeEglGraphics.OpenWindow(t);
        window.BeginDrawing();
        egl.FencePoll = GlSyncWait.TimeoutExpired;
        window.SignalFrame(0);
        egl.FencePoll = GlSyncWait.ConditionSatisfied;

        window.EndDrawing();

        window.CompletedFrames.Should().Be(1);
        egl.Calls.Should().EndWith(["Finish", "ClientWaitSync", "DeleteSync", "ReleaseCurrent"]);
        window.BeginDrawing();
        egl.FencePoll = GlSyncWait.TimeoutExpired;
        window.SignalFrame(1);
        window.Close();
        egl.LiveFences.Should().BeEmpty();
    }

    [Fact]
    public void ABrowserFrameIsCopiedIntoItsLayersPictureWhichIsRemadeOnlyWhenTheFrameSizeChanges()
    {
        var egl = new FakeEglGraphics();
        using TestLayer t = egl.Begin();
        using LinuxDesktopWindow window = FakeEglGraphics.OpenWindow(t);
        egl.Calls.Clear();

        Import(window, BrowserLayer.Page, 1, 64, 32);
        Import(window, BrowserLayer.Page, 1, 64, 32);
        Import(window, BrowserLayer.Page, 1, 48, 32);

        egl.Calls.Count(call => string.Equals(call, "CreateTexture", StringComparison.Ordinal)).Should().Be(2);
        egl.Calls.Count(call => string.Equals(call, "CopyToTexture", StringComparison.Ordinal)).Should().Be(3);
        egl.Deleted.Should().ContainSingle("the 64x32 picture was replaced");
        egl.Calls.Should().NotContain("MakeCurrent", "the main thread never touches the window's context");
        egl.LastCopyTimeout.Should().Be(10_000_000_000UL, "the fixed browser GPU copy timeout is 10 s");
    }

    [Fact]
    public void ClosingReleasesThePicturesAndTheImportSideBeforeTheWindowsContext()
    {
        var egl = new FakeEglGraphics();
        using TestLayer t = egl.Begin();
        LinuxDesktopWindow window = FakeEglGraphics.OpenWindow(t);
        window.IsImportSurfaceless.Should().BeTrue();
        Import(window, BrowserLayer.Popup, 0, 16, 16);
        egl.Calls.Clear();

        window.Close();

        egl.Calls.Should().ContainInOrder("DeleteOwnedTexture", "ReleaseImportSkia", "DestroyImportContext", "MakeCurrent", "ReleaseSkia");
        window.ReleaseFailed.Should().BeFalse();
    }

    private static void Import(LinuxDesktopWindow window, BrowserLayer layer, int picture, int width, int height)
    {
        var frame = new LinuxBrowserFrame(new DmaBuffer([new DmaBufferPlane(5, (uint)(width * 4), 0, (ulong)(width * 4 * height))], 0));
        window.ImportBrowserFrame(layer, picture, frame, Xilium.CefGlue.CefColorType.Rgba8888, width, height);
    }
}
