// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Hardware.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Settings;
using Denice.TestHelpers;
using FluentAssertions;
using SkiaSharp;
using Xilium.CefGlue;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The import side's own logic against a GPU with no hardware: the extensions it requires, the import context it opens in
/// the window context's share group (surfaceless, or on a 1x1 pbuffer), its pictures, the copy that waits for its own fence
/// only and completes the borrowed read on every path, and its teardown. Not hardware tests.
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
        _egl.Calls.Should().NotContain("CreateImportContext");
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
    public void TheImportContextTakesTheWindowContextsPlaceOnThisThreadWithNoSurface()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        _egl.Calls.Clear();

        using LinuxSharedFrame frame = LinuxSharedFrame.Create(graphics);

        frame.IsSurfaceless.Should().BeTrue();
        _egl.Calls.Should().EndWith(["BindImageImport", "ReleaseCurrent", "CreateImportContext", "MakeImportCurrent", "CreateImportSkia"]);
    }

    [Fact]
    public void WithoutSurfacelessContextsTheImportContextIsCurrentOnAOnePixelPbuffer()
    {
        using TestLayer t = _egl.Begin();
        _egl.Extensions = _egl.Extensions.Replace(" " + LinuxSharedFrame.SurfacelessExtension, string.Empty, StringComparison.Ordinal);
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        _egl.Calls.Clear();

        LinuxSharedFrame frame = LinuxSharedFrame.Create(graphics);
        frame.IsSurfaceless.Should().BeFalse();
        _egl.Calls.Should().EndWith(["CreateImportContext", "CreateImportPbuffer", "MakeImportCurrent", "CreateImportSkia"]);
        _egl.Calls.Clear();

        frame.Dispose();

        _egl.Calls.Should().Equal("ReleaseImportSkia", "ReleaseCurrent", "DestroyImportPbuffer", "DestroyImportContext");
        frame.CleanupFailed.Should().BeFalse();
    }

    [Fact]
    public void AnImportContextEglRefusesFailsTheOpenWithTheEglError()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        _egl.Failing.Add("CreateImportContext");
        _egl.Calls.Clear();

        Action create = () => LinuxSharedFrame.Create(graphics);

        create.Should().Throw<InvalidOperationException>().WithMessage("EGL could not create the import context in the window context's share group; error 0x3009.");
        _egl.Calls.Should().NotContain("MakeImportCurrent");
        _egl.Calls.Should().NotContain("DestroyImportContext");
    }

    [Fact]
    public void AnImportSkiaThatCannotBeCreatedReleasesTheImportContext()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        _egl.ImportSkia = SkiaCreation.NoContext;
        _egl.Calls.Clear();

        Action create = () => LinuxSharedFrame.Create(graphics);

        create.Should().Throw<InvalidOperationException>().WithMessage("Skia could not create the import side's GPU context.");
        _egl.Calls.Should().EndWith(["CreateImportSkia", "ReleaseImportSkia", "ReleaseCurrent", "DestroyImportContext"]);
    }

    [Fact]
    public void ACopyWaitsForItsOwnFenceAndReleasesTheBorrowedImage()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        using LinuxSharedFrame frame = LinuxSharedFrame.Create(graphics);
        GpuTexture picture = frame.CreatePicture(Width, Height);
        _egl.Calls.Clear();

        Copy(t, frame, picture);

        _egl.Calls.Should().Equal("CreateDmaBufImage", "TextureFromImage", "GlError", "CopyToTexture", "DeleteTexture", "DestroyImage");
        _egl.LastCopyTimeout.Should().Be(2_000_000_000UL, "the browser's GPU copy timeout bounds the fence wait");
        _egl.LastAttributes.Should().NotBeEmpty();
        using var pixels = new SKBitmap(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        picture.Surface!.ReadPixels(pixels.Info, pixels.GetPixels(), pixels.RowBytes, 0, 0).Should().BeTrue();
        pixels.GetPixel(10, 10).Should().Be(SKColors.Red);
        _egl.Calls.Should().NotContain("Finish", "only the copy's fence is waited on");
    }

    [Fact]
    public void APictureIsAnImportTextureWrappedForTheImportSkiaAndAFailedWrapDeletesIt()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        using LinuxSharedFrame frame = LinuxSharedFrame.Create(graphics);
        _egl.Calls.Clear();

        GpuTexture picture = frame.CreatePicture(Width, Height);

        _egl.Calls.Should().Equal("CreateTexture", "GlError", "WrapImportTexture");
        (picture.Width, picture.Height).Should().Be((Width, Height));
        _egl.Failing.Add("WrapImportTexture");
        Action failed = () => frame.CreatePicture(Width, Height);
        failed.Should().Throw<InvalidOperationException>().WithMessage("The import context could not make a 64x32 picture; GL error 0x0000.");
        _egl.Calls.Should().EndWith("DeleteOwnedTexture");
    }

    [Fact]
    public void ACopyWhoseFenceDoesNotPassFinishesTheImportWorkBeforeFailing()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        using LinuxSharedFrame frame = LinuxSharedFrame.Create(graphics);
        GpuTexture picture = frame.CreatePicture(Width, Height);
        _egl.CopyWait = GlSyncWait.TimeoutExpired;
        _egl.Calls.Clear();

        Action copy = () => Copy(t, frame, picture);

        copy.Should().Throw<BrowserFrameException>().WithMessage("The DMA-BUF copy into the picture did not complete within 2 s (browser.gpuCopyTimeoutSeconds): TimeoutExpired.");
        _egl.Calls.Should().Equal("CreateDmaBufImage", "TextureFromImage", "GlError", "CopyToTexture", "Finish", "DeleteTexture", "DestroyImage");
    }

    [Fact]
    public void AnImageEglRejectsFailsBeforeAnyTexture()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        using LinuxSharedFrame frame = LinuxSharedFrame.Create(graphics);
        GpuTexture picture = frame.CreatePicture(Width, Height);
        _egl.Image = 0;
        _egl.Calls.Clear();

        Action copy = () => Copy(t, frame, picture);

        copy.Should().Throw<InvalidOperationException>().WithMessage("EGL rejected the CEF DMA-BUF format, planes or modifier.");
        _egl.Calls.Should().NotContain("TextureFromImage");
        _egl.Calls.Should().NotContain("DestroyImage");
    }

    [Fact]
    public void ATextureGlesCannotSampleIsDeletedWithItsImageAndNothingIsCopied()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        using LinuxSharedFrame frame = LinuxSharedFrame.Create(graphics);
        GpuTexture picture = frame.CreatePicture(Width, Height);
        _egl.Calls.Clear();
        _egl.QueueGlErrors(0x0500);

        Action copy = () => Copy(t, frame, picture);

        copy.Should().Throw<InvalidOperationException>().WithMessage("GLES cannot sample this DMA-BUF as a two-dimensional texture.");
        _egl.Calls.Should().Equal("CreateDmaBufImage", "TextureFromImage", "GlError", "DeleteTexture", "DestroyImage");
    }

    // Copies with the browser's GPU copy timeout (browser.gpuCopyTimeoutSeconds) at 2 s.
    private static void Copy(TestLayer t, LinuxSharedFrame frame, GpuTexture picture)
    {
        _ = t.Settings(s => s.Override(BrowserSettings.GpuCopyTimeout, TimeSpan.FromSeconds(2)));
        var buffer = new BrowserGpuBuffer([new BrowserGpuPlane(5, Width * 4, 0, Width * 4 * Height)], 0);
        frame.Copy(in buffer, (int)CefColorType.Rgba8888, picture);
    }
}
