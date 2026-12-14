// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Desktop;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux GPU context's own logic against a GPU with no hardware: the start-up order, the software-renderer refusal,
/// extension parsing, EGL error reporting, Skia creation failures and the teardown order. Not hardware tests: they run on
/// every Linux leg. Each test runs on its own layer (<see cref="FakeEglGraphics.Begin"/>).
/// </summary>
public sealed class LinuxGpuContextTests
{
    private readonly FakeEglGraphics _egl = new();

    [Fact]
    public void StartUpBindsGlesAfterInitializingAndCreatesTheWindowWithTheConfigurationsVisual()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();

        _egl.Calls.Should().Equal(
            "OpenDisplay",
            "Initialize",
            "QueryExtensions",
            "BindGles:" + _egl.Extensions,
            "SelectGles",
            "ChooseConfig",
            "ReadVisual",
            "CreateContext",
            "CreateWindowSurface:" + FakeLinuxWindow.Drawable,
            "MakeCurrent",
            "ReadRenderer",
            "CreateSkia");
        _egl.Window.Visual.Should().Be(0x21);
        graphics.Renderer.Should().Be("Tesla T4/PCIe/SSE2");
        graphics.Extensions.Should().Be(_egl.Extensions);
        LinuxGpuContext.EglClientVersion.Should().Be("1.5 fake");
    }

    [Fact]
    public void TheOrbsSpriteSurfaceIsMadeOnThisContextsSkia()
    {
        // The sprite's size is the orb's, checked once for every system (DesktopRunTests); here only where it is made.
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        _egl.Calls.Clear();

        using (OrbScene scene = OrbScene.Create((width, height) => graphics.Egl.CreateSurface(width, height) ?? throw new InvalidOperationException("Skia could not allocate the orb's sprite.")))
        {
            _egl.Calls.Should().Equal(["CreateSurface"], "the orb's sprite surface is made on this context's Skia, which start-up made current");
        }
    }

    [Theory]
    [InlineData("llvmpipe (LLVM 17.0.6, 256 bits)")]
    [InlineData("Gallium 0.4 on SOFTPIPE")]
    [InlineData("Mesa Software Rasterizer")]
    [InlineData("Google SwiftShader")]
    [InlineData("")]
    [InlineData("   ")]
    public void ASoftwareOrUnidentifiedRendererIsRefusedAndEverythingIsReleased(string renderer)
    {
        using TestLayer t = _egl.Begin();
        _egl.Renderer = renderer;

        Action open = () => FakeEglGraphics.Open();

        open.Should().Throw<NotSupportedException>().WithMessage("The EGL display supplied no identifiable hardware renderer: " + renderer);
        _egl.Calls.Should().NotContain("CreateSkia");
        _egl.Calls.Should().ContainInOrder("ReleaseSkia", "ReleaseCurrent", "DestroySurface", "DestroyContext", "Terminate");
        _egl.Window.Disposed.Should().BeTrue();
        _egl.Window.Closed.Should().BeTrue();
    }

    [Fact]
    public void TheSoftwareRendererListIsExactlyTheFourKnownRasterizers() =>
        LinuxGpuContext.SoftwareRenderers.Should().Equal("llvmpipe", "softpipe", "Software Rasterizer", "SwiftShader");

    [Theory]
    [InlineData("OpenDisplay", "open the X11 EGL display")]
    [InlineData("Initialize", "initialize the X11 EGL display")]
    [InlineData("SelectGles", "select GLES")]
    [InlineData("ChooseConfig", "choose an RGBA8 GLES3 configuration")]
    [InlineData("ReadVisual", "read the X11 visual")]
    [InlineData("CreateContext", "create the GLES3 context")]
    [InlineData("CreateWindowSurface", "create the presentation surface")]
    [InlineData("MakeCurrent", "make the GLES context current")]
    public void AFailedEglStepNamesTheOperationAndTheEglError(string step, string operation)
    {
        using TestLayer t = _egl.Begin();
        _egl.Failing.Add(step);
        _egl.Error = 0x3003;

        Action open = () => FakeEglGraphics.Open();

        open.Should().Throw<InvalidOperationException>().WithMessage($"EGL could not {operation}; error 0x3003.");
    }

    [Fact]
    public void NoMatchingConfigurationIsItsOwnFailure()
    {
        using TestLayer t = _egl.Begin();
        _egl.ConfigCount = 0;

        Action open = () => FakeEglGraphics.Open();

        open.Should().Throw<InvalidOperationException>().WithMessage("EGL could not find an RGBA8 GLES3 configuration; error 0x3009.");
        _egl.Window.Visual.Should().BeNull("no window is created without a configuration");
    }

    [Theory]
    [InlineData((int)SkiaCreation.IncompleteInterface, "The GLES interface is incomplete for Skia.")]
    [InlineData((int)SkiaCreation.NoContext, "Skia could not create the Linux GPU context.")]
    public void ASkiaThatCannotBeCreatedFailsWithItsReason(int creation, string message)
    {
        using TestLayer t = _egl.Begin();
        _egl.Skia = (SkiaCreation)creation;

        Action open = () => FakeEglGraphics.Open();

        open.Should().Throw<InvalidOperationException>().WithMessage(message);
    }

    [Fact]
    public void ADisplayThatNeverOpenedIsNotTornDown()
    {
        using TestLayer t = _egl.Begin();
        _egl.Failing.Add("OpenDisplay");

        Action open = () => FakeEglGraphics.Open();

        open.Should().Throw<InvalidOperationException>();
        _egl.Calls.Should().NotContain("ReleaseCurrent");
        _egl.Calls.Should().NotContain("Terminate");
    }

    [Fact]
    public void TeardownDestroysOnlyWhatWasCreated()
    {
        using TestLayer t = _egl.Begin();
        _egl.Failing.Add("CreateWindowSurface");

        Action open = () => FakeEglGraphics.Open();

        open.Should().Throw<InvalidOperationException>();
        _egl.Calls.Should().NotContain("DestroySurface");
        _egl.Calls.Should().ContainInOrder("ReleaseCurrent", "DestroyContext", "Terminate");
    }

    [Fact]
    public void AFailedTeardownStepIsReportedAsCleanupFailure()
    {
        using TestLayer t = _egl.Begin();
        LinuxGpuContext graphics = FakeEglGraphics.Open();
        _egl.Failing.Add("DestroyContext");

        graphics.Dispose();
        graphics.Dispose();

        graphics.CleanupFailed.Should().BeTrue();
        _egl.Calls.Count(call => string.Equals(call, "Terminate", StringComparison.Ordinal)).Should().Be(1);
        _egl.SkiaReleased.Should().BeTrue();
    }

    [Fact]
    public void ACleanTeardownReportsNoFailure()
    {
        using TestLayer t = _egl.Begin();
        LinuxGpuContext graphics = FakeEglGraphics.Open();

        graphics.Dispose();

        graphics.CleanupFailed.Should().BeFalse();
        Action egl = () => _ = graphics.Egl;
        egl.Should().Throw<ObjectDisposedException>();
    }

    [Theory]
    [InlineData("EGL_KHR_image_base EGL_EXT_image_dma_buf_import", "EGL_KHR_image_base", true)]
    [InlineData("  EGL_KHR_image_base   EGL_EXT_image_dma_buf_import ", "EGL_EXT_image_dma_buf_import", true)]
    [InlineData("EGL_KHR_image_base_extended", "EGL_KHR_image_base", false)]
    [InlineData("EGL_KHR_image", "EGL_KHR_image_base", false)]
    [InlineData("egl_khr_image_base", "EGL_KHR_image_base", false)]
    [InlineData("", "EGL_KHR_image_base", false)]
    public void ExtensionListsMatchWholeNamesExactly(string extensions, string name, bool present) =>
        LinuxGpuContext.HasExtension(extensions, name).Should().Be(present);

    [Fact]
    public void AMissingEglExtensionIsNotSupported()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();

        Action require = () => graphics.RequireExtension("EGL_KHR_gl_texture_2D_image");

        require.Should().Throw<NotSupportedException>().WithMessage("The selected EGL display does not support EGL_KHR_gl_texture_2D_image.");
        graphics.RequireExtension("EGL_KHR_image_base");
    }

    [Fact]
    public void GlExtensionsAreReadFromTheContextAndMatchedExactly()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();

        graphics.RequireGlExtension("GL_OES_EGL_image");
        Action require = () => graphics.RequireGlExtension("GL_OES_EGL_image_external");

        require.Should().Throw<NotSupportedException>().WithMessage("The selected GLES context does not support GL_OES_EGL_image_external.");
    }

    [Fact]
    public void PresentingSubmitsSkiaWorkThenSwapsAndReportsAFailedSwap()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        _egl.Calls.Clear();

        graphics.Present();
        _egl.Failing.Add("SwapBuffers");
        Action present = graphics.Present;

        _egl.Calls.Should().StartWith(["FlushSkia", "SwapBuffers"]);
        present.Should().Throw<InvalidOperationException>().WithMessage("EGL could not present the EGL window surface; error 0x3009.");
    }

    [Fact]
    public void TheWindowTargetNeedsAVisibleAreaAndAWrappableFramebuffer()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        using (SKSurface target = graphics.CreateWindowTarget())
        {
            target.Canvas.DeviceClipBounds.Size.Should().Be(new SKSizeI(64, 48));
        }

        _egl.Failing.Add("CreateWindowTarget");
        Action unwrappable = () => graphics.CreateWindowTarget();
        unwrappable.Should().Throw<InvalidOperationException>().WithMessage("Skia could not wrap the EGL window framebuffer.");

        _egl.Window.Resize(0, 48);
        graphics.Window.Pump(ScriptedDesktopBrowser.Create(new DesktopBrowserScript()), SceneFit.FollowsWindow);
        Action hidden = () => graphics.CreateWindowTarget();
        hidden.Should().Throw<InvalidOperationException>().WithMessage("The X11 drawable has no visible area.");
    }
}
