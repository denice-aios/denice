// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.Desktop.Frames;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows compositor context's own logic against adapters, ANGLE and Skia with no GPU: refusing software adapters,
/// the EGL setup order and its error mapping, releasing everything on a failed start, accumulating teardown failures,
/// reallocating the presentation texture on resize, and swapping a window surface in or rolling it back. Not hardware
/// tests: they run on every Windows leg.
/// </summary>
public sealed class WindowsGpuContextTests : IDisposable
{
    private static readonly DisplayAdapter Warp = new("Microsoft Basic Render Driver (WARP)", 0x1414, 0x0001, true);
    private static readonly DisplayAdapter BasicRender = new("Microsoft Basic Render Driver", WindowsGpuContext.MicrosoftVendor, WindowsGpuContext.BasicRenderDevice, false);
    private static readonly DisplayAdapter Broken = new("Broken GPU", 0x8086, 0x1234, false);
    private static readonly DisplayAdapter Hardware = new("Fake GPU", 0x10DE, 0x2204, false);
    private readonly FakeGraphicsAdapters _adapters = new(Hardware);
    private readonly FakeAngle _angle = new();
    private readonly FakeSkiaGpu _skia = new();

    private FakeGpuDevice Device => _adapters.Created[0];

    public void Dispose()
    {
        _adapters.Dispose();
        _skia.Dispose();
    }

    [Fact]
    public void SoftwareAdaptersAreSkippedAndTheFirstHardwareDeviceIsUsed()
    {
        using var adapters = new FakeGraphicsAdapters(Warp, BasicRender, Broken, Hardware);
        adapters.Failures[2] = unchecked((int)0x887A0004);

        using IGpuDevice device = WindowsGpuContext.CreateHardwareDevice(adapters);

        device.Should().BeSameAs(adapters.Created.Single());
        adapters.CreateAttempts.Should().Equal(2u, 3u);
    }

    [Fact]
    public void WithoutAHardwareAdapterTheRefusalNamesEveryAdapterAndWhy()
    {
        using var adapters = new FakeGraphicsAdapters(Warp, BasicRender, Broken);
        adapters.Failures[2] = unchecked((int)0x887A0004);

        Action create = () => WindowsGpuContext.CreateHardwareDevice(adapters);

        create.Should().Throw<InvalidOperationException>().Which.Message.Should().Be(
            "No hardware D3D11 adapter with video support is available; software rendering is not substituted. Adapters: "
            + "Microsoft Basic Render Driver (WARP) (vendor=0x1414; device=0x0001): software adapter; "
            + "Microsoft Basic Render Driver (vendor=0x1414; device=0x008C): software adapter; "
            + "Broken GPU (vendor=0x8086; device=0x1234): D3D11CreateDevice HRESULT 0x887A0004.");
        adapters.CreateAttempts.Should().Equal(2u);
    }

    [Fact]
    public void WithNoAdapterAtAllTheRefusalSaysSo()
    {
        using var none = new FakeGraphicsAdapters();

        Action create = () => WindowsGpuContext.CreateHardwareDevice(none);

        create.Should().Throw<InvalidOperationException>().WithMessage("*Adapters: none.");
    }

    [Theory]
    [InlineData(0x1414u, 0x008Cu, false, true)]
    [InlineData(0x1414u, 0x0001u, true, true)]
    [InlineData(0x10DEu, 0x2204u, true, true)]
    [InlineData(0x1414u, 0x0001u, false, false)]
    [InlineData(0x10DEu, 0x008Cu, false, false)]
    public void ASoftwareAdapterIsFlaggedByDxgiOrIsTheBasicRenderDriver(uint vendor, uint device, bool flagged, bool expected) =>
        WindowsGpuContext.IsSoftwareAdapter(new DisplayAdapter("adapter", vendor, device, flagged)).Should().Be(expected);

    [Fact]
    public void CreateBindsAngleToTheDeviceInOrderAndReleasesTheAdapters()
    {
        using WindowsGpuContext context = Open();

        _adapters.IsDisposed.Should().BeTrue();
        Device.IsMultithreadProtected.Should().BeTrue("Media Foundation shares the compositor's device");
        _angle.D3DDevice.Should().Be(FakeGpuDevice.Pointer);
        _angle.Calls.Should().Equal("CreateDevice", "GetPlatformDisplay", "Initialize", "BindGlesApi", "ChooseConfig", "CreateContext", "CreatePbuffer", "MakeCurrent");
        _angle.CurrentSurfaces.Should().Equal(_angle.Pbuffer);
        context.SkiaBackend.Should().Be("Fake");
        context.Device.Should().BeSameAs(Device);
    }

    [Theory]
    [InlineData("CreateDevice", "import the D3D11 device")]
    [InlineData("GetPlatformDisplay", "create the device display")]
    [InlineData("Initialize", "initialize the device display")]
    [InlineData("BindGlesApi", "select OpenGL ES")]
    [InlineData("ChooseConfig", "choose an RGBA8 GLES3 configuration")]
    [InlineData("CreateContext", "create the GLES3 context")]
    [InlineData("CreatePbuffer", "create the context surface")]
    [InlineData("MakeCurrent", "make the graphics context current")]
    public void AFailedEglStepIsNamedWithItsEglErrorAndTheStartReleasesTheDevice(string step, string operation)
    {
        _angle.Failing.Add(step);
        bool skiaCreated = false;

        Action create = () => WindowsGpuContext.Create(_adapters, _angle, () =>
        {
            skiaCreated = true;
            return _skia;
        });

        create.Should().Throw<InvalidOperationException>().WithMessage($"ANGLE could not {operation}; EGL error 0x300C.");
        skiaCreated.Should().BeFalse();
        Device.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void NoMatchingConfigurationIsRefused()
    {
        _angle.ConfigCount = 0;

        Action create = () => Open();

        create.Should().Throw<InvalidOperationException>().WithMessage("ANGLE could not find an RGBA8 GLES3 configuration; EGL error 0x300C.");
    }

    [Fact]
    public void ASkiaContextThatCannotBeCreatedReleasesEveryEglResource()
    {
        Action create = () => WindowsGpuContext.Create(_adapters, _angle, () => throw new InvalidOperationException("Skia could not create the GPU context."));

        create.Should().Throw<InvalidOperationException>().WithMessage("Skia could not create the GPU context.");
        _angle.DestroyedSurfaces.Should().Equal(_angle.Pbuffer);
        _angle.Calls.Should().ContainInOrder("DestroyContext", "Terminate", "ReleaseDevice");
        _angle.CurrentSurfaces[^1].Should().Be(0, "teardown releases the current context first");
        Device.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void DisposeReleasesEverythingOnceAndReportsACleanTeardown()
    {
        WindowsGpuContext context = Open();
        context.AttachWindow(0x77);
        context.CreatePresentationTarget(64, 48).Dispose();

        context.Dispose();
        int calls = _angle.Calls.Count;
        context.Dispose();

        _skia.IsDisposed.Should().BeTrue();
        Device.Created.Single().IsDisposed.Should().BeTrue();
        Device.IsDisposed.Should().BeTrue();
        _angle.DestroyedSurfaces.Should().Contain(new[] { _angle.TextureSurfaces.Single(), _angle.WindowSurfaces.Single() });
        context.CleanupFailed.Should().BeFalse();
        _angle.Calls.Should().HaveCount(calls, "a second dispose does nothing");
    }

    [Theory]
    [InlineData("DestroyContext")]
    [InlineData("Terminate")]
    [InlineData("ReleaseDevice")]
    [InlineData("MakeCurrent")]
    public void AFailedReleaseDuringTeardownIsReported(string step)
    {
        WindowsGpuContext context = Open();
        _angle.Failing.Add(step);

        context.Dispose();

        context.CleanupFailed.Should().BeTrue();
        Device.IsDisposed.Should().BeTrue("every later release still runs");
    }

    [Fact]
    public void FailedSurfaceReleasesAccumulateAcrossTheLifetime()
    {
        WindowsGpuContext context = Open();
        _angle.FailDestroySurface = true;
        context.AttachWindow(0x77);
        context.CleanupFailed.Should().BeTrue("the replaced pbuffer was not destroyed");

        _angle.FailDestroySurface = false;
        context.Dispose();

        context.CleanupFailed.Should().BeTrue("a later clean teardown does not clear an earlier failure");
    }

    [Fact]
    public void AttachWindowSwapsTheWindowSurfaceInAndDestroysThePbuffer()
    {
        using WindowsGpuContext context = Open();
        nint pbuffer = _angle.Pbuffer;

        context.AttachWindow(0x77);
        context.MakeCurrent();
        context.Present();

        nint window = _angle.WindowSurfaces.Single();
        _angle.Windows.Should().Equal(0x77);
        _angle.DestroyedSurfaces.Should().Equal(pbuffer);
        _angle.CurrentSurfaces.Should().Equal(pbuffer, window, window);
        _angle.Presented.Should().Equal(window);
        _skia.Resets.Should().Be(1);
        _skia.Flushes.Should().Be(1, "presenting submits Skia's drawing first");
        context.CleanupFailed.Should().BeFalse();
    }

    [Fact]
    public void AWindowSurfaceThatCannotBeMadeCurrentIsDestroyedAndThePbufferKept()
    {
        using WindowsGpuContext context = Open();
        nint pbuffer = _angle.Pbuffer;
        _angle.FailWindowCurrent = true;

        Action attach = () => context.AttachWindow(0x77);

        attach.Should().Throw<InvalidOperationException>().WithMessage("ANGLE could not make the window surface current.");
        _angle.DestroyedSurfaces.Should().Equal(_angle.WindowSurfaces.Single());
        context.MakeCurrent();
        _angle.CurrentSurfaces[^1].Should().Be(pbuffer, "the context keeps its bootstrap surface");
        _skia.Resets.Should().Be(0);
        context.CleanupFailed.Should().BeFalse();
    }

    [Fact]
    public void AWindowSurfaceThatCannotBeCreatedIsAnEglError()
    {
        using WindowsGpuContext context = Open();
        _angle.Failing.Add("CreateWindowSurface");

        Action attach = () => context.AttachWindow(0x77);

        attach.Should().Throw<InvalidOperationException>().WithMessage("ANGLE could not create the window presentation surface; EGL error 0x300C.");
        _angle.DestroyedSurfaces.Should().BeEmpty();
    }

    [Fact]
    public void ThePresentationTextureIsReallocatedOnlyWhenTheSizeChanges()
    {
        using WindowsGpuContext context = Open();

        context.CreatePresentationTarget(64, 48).Dispose();
        context.CreatePresentationTarget(64, 48).Dispose();

        FakeGpuTexture first = Device.Created.Single();
        nint firstSurface = _angle.TextureSurfaces.Single();
        context.Presentation.Should().BeSameAs(first);
        first.Layout.Should().Be(new GpuTextureLayout(64, 48, GpuFormat.Rgba8, 1, 1, 1));
        Device.CreatedUses.Single().Should().Be(GpuTextureUse.RenderTarget | GpuTextureUse.ShaderResource);
        _angle.SurfaceTextures.Should().Equal(first.NativePointer);

        using (SKSurface resized = context.CreatePresentationTarget(80, 60))
        {
            resized.Canvas.DeviceClipBounds.Size.Should().Be(new SKSizeI(80, 60));
        }

        FakeGpuTexture second = Device.Created[1];
        Device.Created.Should().HaveCount(2);
        first.IsDisposed.Should().BeTrue();
        _angle.DestroyedSurfaces.Should().Equal(firstSurface);
        context.Presentation.Should().BeSameAs(second);
        _angle.CurrentSurfaces.Where(surface => surface == _angle.TextureSurfaces[1]).Should().ContainSingle();
        _skia.Framebuffers.Should().Equal(new SKSizeI(64, 48), new SKSizeI(64, 48), new SKSizeI(80, 60));
    }

    [Fact]
    public void APresentationSurfaceThatCannotBeCreatedReleasesItsTexture()
    {
        using WindowsGpuContext context = Open();
        _angle.Failing.Add("CreateTextureSurface");

        Action target = () => context.CreatePresentationTarget(64, 48);

        target.Should().Throw<InvalidOperationException>().WithMessage("ANGLE could not create the owned D3D11 composition surface.");
        Device.Created.Single().IsDisposed.Should().BeTrue();
        ((Func<IGpuTexture>)(() => context.Presentation)).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void AFramebufferSkiaCannotWrapIsRefused()
    {
        using WindowsGpuContext context = Open();
        _skia.FramebufferFails = true;

        ((Action)(() => context.CreateWindowTarget(32, 32))).Should().Throw<InvalidOperationException>().WithMessage("Skia could not create the ANGLE window framebuffer.");
        ((Action)(() => context.CreatePresentationTarget(32, 32))).Should().Throw<InvalidOperationException>().WithMessage("Skia could not wrap the composition framebuffer.");
    }

    [Fact]
    public void DrawTextureImportsBindsDrawsAndReleasesTheImage()
    {
        using WindowsGpuContext context = Open();
        var texture = FakeGpuTexture.Create(32, 16, GpuFormat.Bgra8);
        using var target = SKSurface.Create(new SKImageInfo(64, 64));

        context.DrawTexture(texture, target.Canvas, SKRect.Create(32, 16), SKRect.Create(64, 64));

        _angle.ImportedTextures.Should().Equal(texture.NativePointer);
        _skia.Textures.Should().Equal(new FakeSkiaGpu.DrawnTexture(7, 32, 16));
        _skia.FlushesAndWaits.Should().Be(1);
        _angle.Finishes.Should().Be(1);
        _angle.DeletedTextures.Should().Equal(7u);
        _angle.DestroyedImages.Should().Equal(_angle.Images.Single());
        context.CleanupFailed.Should().BeFalse();
    }

    [Fact]
    public void ATextureThatCannotBeBoundIsReleasedAndRefused()
    {
        using WindowsGpuContext context = Open();
        _angle.GlErrorCode = 0x0500;
        using var target = SKSurface.Create(new SKImageInfo(8, 8));

        Action draw = () => context.DrawTexture(FakeGpuTexture.Create(8, 8, GpuFormat.Rgba8), target.Canvas, SKRect.Create(8, 8), SKRect.Create(8, 8));

        draw.Should().Throw<InvalidOperationException>().WithMessage("ANGLE could not bind the owned browser texture.");
        _skia.Textures.Should().BeEmpty();
        _angle.Finishes.Should().Be(1);
        _angle.DeletedTextures.Should().Equal(7u);
        _angle.DestroyedImages.Should().ContainSingle();
    }

    [Fact]
    public void ATextureSkiaCannotWrapIsReleasedAndRefused()
    {
        using WindowsGpuContext context = Open();
        _skia.TextureFails = true;
        using var target = SKSurface.Create(new SKImageInfo(8, 8));

        Action draw = () => context.DrawTexture(FakeGpuTexture.Create(8, 8, GpuFormat.Rgba8), target.Canvas, SKRect.Create(8, 8), SKRect.Create(8, 8));

        draw.Should().Throw<InvalidOperationException>().WithMessage("Skia could not wrap the owned browser texture.");
        _skia.FlushesAndWaits.Should().Be(0);
        _angle.DestroyedImages.Should().ContainSingle();
    }

    [Fact]
    public void ATextureThatCannotBeImportedIsAnEglError()
    {
        using WindowsGpuContext context = Open();
        _angle.Failing.Add("CreateTextureImage");
        using var target = SKSurface.Create(new SKImageInfo(8, 8));

        Action draw = () => context.DrawTexture(FakeGpuTexture.Create(8, 8, GpuFormat.Rgba8), target.Canvas, SKRect.Create(8, 8), SKRect.Create(8, 8));

        draw.Should().Throw<InvalidOperationException>().WithMessage("ANGLE could not import the owned browser D3D11 texture; EGL error 0x300C.");
        _angle.Finishes.Should().Be(0);
    }

    [Fact]
    public void TheAdapterIsDescribedWithItsPciIdentifiers()
    {
        using WindowsGpuContext context = Open();

        context.DescribeAdapter().Should().Be("Fake GPU; vendor=0x10DE; device=0x2204");
    }

    [Fact]
    public void TheOrbsParticleSpriteIsAnOffscreenSurfaceOnTheContextsSkia()
    {
        using WindowsGpuContext context = Open();

        using (OrbScene scene = OrbScene.Create(context.CreateSurface))
        {
            _skia.Surfaces.Should().Equal(new SKSizeI(16, 16));
        }

        _angle.Calls.Should().Contain("MakeCurrent", "the surface is created on the current context");
    }

    private WindowsGpuContext Open() => WindowsGpuContext.Create(_adapters, _angle, () => _skia);
}
