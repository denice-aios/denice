// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using FluentAssertions;
using SkiaSharp;
using Xilium.CefGlue;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The DMA-BUF importer's own logic against a GPU with no hardware: the extensions it requires, the copy, and the order
/// that completes the borrowed read on every path (drain, abandon on a failed flush, then release the texture and image).
/// Not hardware tests.
/// </summary>
public sealed class LinuxSharedFrameTests
{
    private const int Width = 64;
    private const int Height = 32;
    private readonly FakeEglGraphics _egl = new();

    [Theory]
    [InlineData("EGL_KHR_image_base")]
    [InlineData("EGL_EXT_image_dma_buf_import")]
    [InlineData("EGL_EXT_image_dma_buf_import_modifiers")]
    public void EachRequiredEglExtensionMustBePresent(string missing)
    {
        using TestLayer t = _egl.Begin();
        _egl.Extensions = string.Join(' ', _egl.Extensions.Split(' ').Where(name => !string.Equals(name, missing, StringComparison.Ordinal)));
        using LinuxGpuContext graphics = FakeEglGraphics.Open();

        Action create = () => LinuxSharedFrame.Create(graphics);

        create.Should().Throw<NotSupportedException>().WithMessage($"*{missing}*");
        _egl.Calls.Should().NotContain("BindImageImport");
    }

    [Fact]
    public void TheGlesImageExtensionMustBePresent()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        _egl.GlExtensions.Remove("GL_OES_EGL_image");

        Action create = () => LinuxSharedFrame.Create(graphics);

        create.Should().Throw<NotSupportedException>().WithMessage("*GL_OES_EGL_image*");
    }

    [Fact]
    public void ACopyDrawsTheImportedImageAndCompletesTheBorrowedReadBeforeReleasingIt()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        using LinuxSharedFrame frame = LinuxSharedFrame.Create(graphics);
        _egl.Calls.Clear();

        Copy(frame);

        _egl.Calls.Should().Equal(
            "MakeCurrent",
            "CreateDmaBufImage",
            "TextureFromImage",
            "GlError",
            "ResetSkia",
            "WrapTexture",
            "CreateSurface",
            "FlushSkiaAndWait",
            "FlushSkiaAndWait",
            "Finish",
            "DeleteTexture",
            "DestroyImage",
            "ResetSkia");
        _egl.LastAttributes.Should().NotBeEmpty();
        frame.Surface.Canvas.DeviceClipBounds.Size.Should().Be(new SKSizeI(Width, Height));
        using var pixels = new SKBitmap(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        frame.Surface.ReadPixels(pixels.Info, pixels.GetPixels(), pixels.RowBytes, 0, 0).Should().BeTrue();
        pixels.GetPixel(10, 10).Should().Be(SKColors.Red);
    }

    [Fact]
    public void TheOwnedSurfaceIsReusedAtTheSameSize()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        using LinuxSharedFrame frame = LinuxSharedFrame.Create(graphics);
        Copy(frame);
        _egl.Calls.Clear();

        Copy(frame);

        _egl.Calls.Should().NotContain("CreateSurface");
    }

    [Fact]
    public void AnImageEglRejectsFailsBeforeAnyTexture()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        using LinuxSharedFrame frame = LinuxSharedFrame.Create(graphics);
        _egl.Image = 0;
        _egl.Calls.Clear();

        Action copy = () => Copy(frame);

        copy.Should().Throw<InvalidOperationException>().WithMessage("EGL rejected the CEF DMA-BUF format, planes or modifier.");
        _egl.Calls.Should().NotContain("TextureFromImage");
        _egl.Calls.Should().NotContain("DestroyImage");
    }

    [Fact]
    public void ATextureGlesCannotSampleIsDeletedWithItsImageAndNothingIsDrained()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        using LinuxSharedFrame frame = LinuxSharedFrame.Create(graphics);
        _egl.Calls.Clear();
        _egl.QueueGlErrors(0x0500);

        Action copy = () => Copy(frame);

        copy.Should().Throw<InvalidOperationException>().WithMessage("GLES cannot sample this DMA-BUF as a two-dimensional texture.");
        _egl.Calls.Should().Equal("MakeCurrent", "CreateDmaBufImage", "TextureFromImage", "GlError", "DeleteTexture", "DestroyImage", "ResetSkia");
        Action surface = () => _ = frame.Surface;
        surface.Should().Throw<InvalidOperationException>().WithMessage("No Linux browser frame has arrived.");
    }

    [Fact]
    public void AnImageSkiaCannotWrapIsReleasedWithoutDraining()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        using LinuxSharedFrame frame = LinuxSharedFrame.Create(graphics);
        _egl.Failing.Add("WrapTexture");
        _egl.Calls.Clear();

        Action copy = () => Copy(frame);

        copy.Should().Throw<InvalidOperationException>().WithMessage("Skia could not wrap the imported DMA-BUF texture.");
        _egl.Calls.Should().NotContain("Finish");
        _egl.Calls.Should().EndWith(["DeleteTexture", "DestroyImage", "ResetSkia"]);
    }

    [Fact]
    public void AFailedDrainAbandonsSkiaThenFinishesAndReleasesWithoutResettingTheAbandonedContext()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        using LinuxSharedFrame frame = LinuxSharedFrame.Create(graphics);
        _egl.Calls.Clear();

        // The copy's own flush fails; the drain's flush fails again and abandons the context.
        _egl.FlushAndWaitFailsAfter = 0;

        Action copy = () => Copy(frame);

        copy.Should().Throw<InvalidOperationException>().WithMessage("fake GPU flush failure");
        _egl.Calls.Should().EndWith(["FlushSkiaAndWait", "FlushSkiaAndWait", "AbandonSkia", "Finish", "DeleteTexture", "DestroyImage"]);
        _egl.IsSkiaAbandoned.Should().BeTrue();
    }

    [Fact]
    public void AFailedDrainAfterASuccessfulCopyAlsoAbandonsAndReleases()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        using LinuxSharedFrame frame = LinuxSharedFrame.Create(graphics);
        _egl.Calls.Clear();
        _egl.FlushAndWaitFailsAfter = 1;

        Action copy = () => Copy(frame);

        copy.Should().Throw<InvalidOperationException>().WithMessage("fake GPU flush failure");
        _egl.Calls.Should().EndWith(["AbandonSkia", "Finish", "DeleteTexture", "DestroyImage"]);
    }

    private static void Copy(LinuxSharedFrame frame)
    {
        var buffer = new BrowserGpuBuffer([new BrowserGpuPlane(5, Width * 4, 0, Width * 4 * Height)], 0);
        frame.Copy(in buffer, (int)CefColorType.Rgba8888, Width, Height);
    }
}
