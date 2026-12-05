// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Desktop;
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
    public void WithoutARecordingTheLayoutIsDrawnStraightIntoTheWindowSurface()
    {
        var egl = new FakeEglGraphics();
        using TestLayer t = egl.Begin();
        using LinuxDesktopWindow window = FakeEglGraphics.OpenWindow(t);
        egl.Calls.Clear();

        FakeEglGraphics.Present(window, 0);

        egl.Calls.Should().ContainInOrder("CreateWindowTarget", "SwapBuffers");
        egl.Textures.Should().BeEmpty("no texture is needed when nothing records the frame");
        Action recorded = () => window.RecordedTexture();
        recorded.Should().Throw<InvalidOperationException>().WithMessage("No frame has been presented for recording.");
    }

    [Fact]
    public void WhileRecordingTheFrameIsDrawnIntoAnOwnedTexturePresentedOneToOneAndRecorded()
    {
        var egl = new FakeEglGraphics();
        using TestLayer t = egl.Begin();
        using LinuxDesktopWindow window = FakeEglGraphics.OpenWindow(t);
        window.StartRecording(new SKSizeI(64, 48));

        FakeEglGraphics.Present(window, 0);
        FakeEglGraphics.Present(window, 0.1);

        egl.Textures.Should().ContainSingle("the presentation texture is kept while the window's size holds");
        LinuxOwnedTexture recorded = window.RecordedTexture();
        recorded.Width.Should().Be(64);
        recorded.Height.Should().Be(48);
        recorded.Texture.Should().Be(egl.Textures[0].Name, "at the recording size the presented texture itself is recorded");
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

        egl.Textures.Should().ContainSingle("the composition's texture is the recorded frame: no fitted copy is needed");
        LinuxOwnedTexture recorded = window.RecordedTexture();
        recorded.Width.Should().Be(128);
        recorded.Height.Should().Be(72);
        recorded.Texture.Should().Be(egl.Textures[0].Name);
        egl.Textures.Should().ContainSingle();
        SKBitmap shown = egl.ShownFrame!;
        shown.Width.Should().Be(64, "the window's drawable keeps the window's size");
        shown.Height.Should().Be(48);
        shown.GetPixel(32, 2).Should().Be(OrbScene.Ground, "128x72 fits 64x48 as 64x36 from 6 pixels down, with bars of the ground");
        shown.GetPixel(32, 45).Should().Be(OrbScene.Ground);
        shown.GetPixel(32, 24).Should().NotBe(OrbScene.Ground, "the composition's centre, its orb, is the window's centre");
    }

    [Fact]
    public void AFrameOfAnotherSizeThanTheRecordingIsFittedIntoATextureOfTheRecordingSize()
    {
        var egl = new FakeEglGraphics();
        using TestLayer t = egl.Begin();
        using LinuxDesktopWindow window = FakeEglGraphics.OpenWindow(t);
        window.StartRecording(new SKSizeI(32, 24));
        FakeEglGraphics.Present(window, 0);

        LinuxOwnedTexture recorded = window.RecordedTexture();

        recorded.Width.Should().Be(32);
        recorded.Height.Should().Be(24);
        egl.Textures.Should().HaveCount(2);
    }
}
