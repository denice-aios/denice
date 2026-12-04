// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux desktop host's behavior, and its window's own part against a GPU and an X11 window with no hardware, that need
/// no display or graphics device, run on every Linux test leg.
/// </summary>
public sealed class DesktopBehaviorTests
{
    private static readonly OrbScene Scene = OrbScene.Create((width, height) => SKSurface.Create(new SKImageInfo(width, height)));

    [Fact]
    public void TheHostRequiresItsBaseDirectoryAndMixer()
    {
        string baseDirectory = SystemServicesBuilder.Real().Build().Environment.GetBaseDirectory();
        Assert.Throws<ArgumentNullException>(() => LinuxDesktopHost.Create(null!));
        Assert.Throws<ArgumentException>(() => LinuxDesktopHost.Create(string.Empty));
        Assert.Throws<ArgumentNullException>(() => LinuxDesktopHost.Create(baseDirectory, null!));
    }

    [Fact]
    public void TheHostWithGivenPageSpeechRequiresItsBaseDirectoryAndMixer()
    {
        string baseDirectory = SystemServicesBuilder.Real().Build().Environment.GetBaseDirectory();
        using BrowserMixer audio = LinuxBrowserAudioMixer.Create();
        Assert.Throws<ArgumentNullException>(() => LinuxDesktopHost.Create(null!, audio, null));
        Assert.Throws<ArgumentException>(() => LinuxDesktopHost.Create(string.Empty, audio, null));
        Assert.Throws<ArgumentNullException>(() => LinuxDesktopHost.Create(baseDirectory, null!, null));
        Assert.NotNull(DesktopRun.Create(LinuxDesktopHost.Create(baseDirectory, audio, null)));
    }

    [Fact]
    public void TheProductionHostGetsPageSpeechOnlyFromTheSpeechEngineSeam_WhichShipsNone()
    {
        // The two-argument factory builds its speech only through CreateSpeech, which needs an engine from the speech engine
        // seam. That seam ships no engine, so a production desktop has no page speech and loads no speech extension. Only
        // tests hand a speech to the three-argument factory.
        using ISpeechEngine? engine = LinuxSpeechEngines.Create();
        Assert.Null(engine);
        using BrowserMixer audio = LinuxBrowserAudioMixer.Create();
        IDesktopHost host = LinuxDesktopHost.Create(SystemServicesBuilder.Real().Build().Environment.GetBaseDirectory(), audio);
        Assert.Same(NoPageSpeech.Instance, host.Speech);
    }

    [Fact]
    public void TheWindowReportsTheContextsSizeRendererAndTitleAndReleasesItsContext()
    {
        using var egl = new FakeEglGraphics();
        using LinuxGpuContext graphics = egl.Open();
        LinuxDesktopWindow window = LinuxDesktopWindow.Create(graphics);

        window.IsOpen.Should().BeTrue();
        window.PixelSize.Should().Be(new SKSizeI(64, 48));
        window.Renderer.Should().Be(egl.Renderer);
        window.BeginIteration().Should().BeSameAs(NoIterationScope.Instance);
        window.ShowStatus("DENICE — Recording failed: disk full");
        egl.Window!.Titles.Should().Equal("DENICE — Recording failed: disk full");
        window.Dispose();
        window.Dispose();

        egl.Window.Disposed.Should().BeTrue();
        window.ReleaseFailed.Should().BeFalse();
    }

    [Fact]
    public void WithoutARecordingTheLayoutIsDrawnStraightIntoTheWindowSurface()
    {
        using var egl = new FakeEglGraphics();
        using LinuxGpuContext graphics = egl.Open();
        using LinuxDesktopWindow window = LinuxDesktopWindow.Create(graphics);
        egl.Calls.Clear();

        window.Present(0, Layout(window));

        egl.Calls.Should().ContainInOrder("CreateWindowTarget", "SwapBuffers");
        egl.Textures.Should().BeEmpty("no texture is needed when nothing records the frame");
        Action recorded = () => window.RecordedTexture();
        recorded.Should().Throw<InvalidOperationException>().WithMessage("No frame has been presented for recording.");
    }

    [Fact]
    public void WhileRecordingTheFrameIsDrawnIntoAnOwnedTexturePresentedOneToOneAndRecorded()
    {
        using var egl = new FakeEglGraphics();
        using LinuxGpuContext graphics = egl.Open();
        using LinuxDesktopWindow window = LinuxDesktopWindow.Create(graphics);
        window.StartRecording(new SKSizeI(64, 48));

        window.Present(0, Layout(window));
        window.Present(0.1, Layout(window));

        egl.Textures.Should().ContainSingle("the presentation texture is kept while the window's size holds");
        LinuxOwnedTexture recorded = window.RecordedTexture();
        recorded.Width.Should().Be(64);
        recorded.Height.Should().Be(48);
        recorded.Texture.Should().Be(egl.Textures[0].Name, "at the recording size the presented texture itself is recorded");
    }

    [Fact]
    public void AFrameOfAnotherSizeThanTheRecordingIsFittedIntoATextureOfTheRecordingSize()
    {
        using var egl = new FakeEglGraphics();
        using LinuxGpuContext graphics = egl.Open();
        using LinuxDesktopWindow window = LinuxDesktopWindow.Create(graphics);
        window.StartRecording(new SKSizeI(32, 24));
        window.Present(0, Layout(window));

        LinuxOwnedTexture recorded = window.RecordedTexture();

        recorded.Width.Should().Be(32);
        recorded.Height.Should().Be(24);
        egl.Textures.Should().HaveCount(2);
    }

    private static SceneLayout Layout(LinuxDesktopWindow window)
    {
        SKSizeI size = window.PixelSize;
        return new SceneLayout(Scene, window.PointSize, SKRect.Create(size.Width, size.Height), CenteredOrbSlot.In(window.PointSize), null, null, default, OrbPose.AtRest(OrbLook.Idle));
    }
}
