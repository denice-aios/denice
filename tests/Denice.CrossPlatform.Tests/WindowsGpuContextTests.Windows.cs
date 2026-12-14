// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows compositor context's own logic against adapters, ANGLE and Skia with no GPU: refusing software adapters,
/// the EGL setup order and its error mapping, releasing everything on a failed start, accumulating teardown failures,
/// reallocating the presentation texture on resize and binding it once per texture, drawing a texture without waiting,
/// creating the import device on the compositor's adapter, and swapping a window surface in or rolling it back. Not hardware
/// tests: they run on every Windows leg. Each test fakes the GPU services on its own layer (<see cref="Fake"/>).
/// </summary>
public sealed class WindowsGpuContextTests
{
    private static readonly DisplayAdapter Warp = new("Microsoft Basic Render Driver (WARP)", 0x1414, 0x0001, true, 0x1_0000_0001);
    private static readonly DisplayAdapter BasicRender = new("Microsoft Basic Render Driver", WindowsGpuContext.MicrosoftVendor, WindowsGpuContext.BasicRenderDevice, false, 0x1_0000_0002);
    private static readonly DisplayAdapter Broken = new("Broken GPU", 0x8086, 0x1234, false, 0x1_0000_0003);
    private static readonly DisplayAdapter Hardware = new("Fake GPU", 0x10DE, 0x2204, false, 0x1_0000_A001);
    private readonly FakeGraphicsAdapters _adapters = new(Hardware);
    private readonly FakeAngle _angle = new();
    private readonly FakeSkiaGpu _skia = new();

    private FakeGpuDevice Device => _adapters.Created[0];

    [Fact]
    public void SoftwareAdaptersAreSkippedAndTheFirstHardwareDeviceIsUsed()
    {
        var adapters = new FakeGraphicsAdapters(Warp, BasicRender, Broken, Hardware);
        using TestLayer t = adapters.Use(TestLookup.Begin(Unfaked.Fail));
        adapters.Failures[2] = unchecked((int)0x887A0004);

        Handle device = WindowsGpuContext.CreateHardwareDevice(adapters.Open());

        device.Should().BeSameAs(adapters.Created.Single().State);
        adapters.CreateAttempts.Should().Equal(2u, 3u);
    }

    [Fact]
    public void WithoutAHardwareAdapterTheRefusalNamesEveryAdapterAndWhy()
    {
        var adapters = new FakeGraphicsAdapters(Warp, BasicRender, Broken);
        using TestLayer t = adapters.Use(TestLookup.Begin(Unfaked.Fail));
        adapters.Failures[2] = unchecked((int)0x887A0004);

        Action create = () => WindowsGpuContext.CreateHardwareDevice(adapters.Open());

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
        var none = new FakeGraphicsAdapters();
        using TestLayer t = none.Use(TestLookup.Begin(Unfaked.Fail));

        Action create = () => WindowsGpuContext.CreateHardwareDevice(none.Open());

        create.Should().Throw<InvalidOperationException>().WithMessage("*Adapters: none.");
    }

    [Theory]
    [InlineData(0x1414u, 0x008Cu, false, true)]
    [InlineData(0x1414u, 0x0001u, true, true)]
    [InlineData(0x10DEu, 0x2204u, true, true)]
    [InlineData(0x1414u, 0x0001u, false, false)]
    [InlineData(0x10DEu, 0x008Cu, false, false)]
    public void ASoftwareAdapterIsFlaggedByDxgiOrIsTheBasicRenderDriver(uint vendor, uint device, bool flagged, bool expected) =>
        WindowsGpuContext.IsSoftwareAdapter(new DisplayAdapter("adapter", vendor, device, flagged, 0x1_0000_0004)).Should().Be(expected);

    [Fact]
    public void CreateBindsAngleToTheDeviceInOrderAndReleasesTheAdapters()
    {
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();

        _adapters.IsDisposed.Should().BeTrue();
        Device.IsMultithreadProtected.Should().BeTrue("Media Foundation shares the compositor's device");
        _angle.D3DDevice.Should().Be(FakeGpuDevice.Pointer);
        _angle.Calls.Should().Equal("CreateDevice", "GetPlatformDisplay", "Initialize", "BindGlesApi", "ChooseConfig", "CreateContext", "CreatePbuffer", "MakeCurrent");
        _angle.CurrentSurfaces.Should().Equal(_angle.Pbuffer);
        context.SkiaBackend.Should().Be("Fake");
        context.Device.Should().BeSameAs(Device.State);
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
        using TestLayer t = Fake();
        _angle.Failing.Add(step);

        Action create = () => WindowsGpuContext.Create();

        create.Should().Throw<InvalidOperationException>().WithMessage($"ANGLE could not {operation}; EGL error 0x300C.");
        _skia.IsCreated.Should().BeFalse();
        Device.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void NoMatchingConfigurationIsRefused()
    {
        using TestLayer t = Fake();
        _angle.ConfigCount = 0;

        Action create = () => Open();

        create.Should().Throw<InvalidOperationException>().WithMessage("ANGLE could not find an RGBA8 GLES3 configuration; EGL error 0x300C.");
    }

    [Fact]
    public void ASkiaContextThatCannotBeCreatedReleasesEveryEglResource()
    {
        using TestLayer t = Fake();
        _skia.CreateFailure = new InvalidOperationException("Skia could not create the GPU context.");

        Action create = () => WindowsGpuContext.Create();

        create.Should().Throw<InvalidOperationException>().WithMessage("Skia could not create the GPU context.");
        _angle.DestroyedSurfaces.Should().Equal(_angle.Pbuffer);
        _angle.Calls.Should().ContainInOrder("DestroyContext", "Terminate", "ReleaseDevice");
        _angle.CurrentSurfaces[^1].Should().Be(0, "teardown releases the current context first");
        Device.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void DisposeReleasesEverythingOnceAndReportsACleanTeardown()
    {
        using TestLayer t = Fake();
        WindowsGpuContext context = Open();
        context.AttachWindow(new Win32WindowReference(new Win32WindowState { Window = 0x77 }));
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
        using TestLayer t = Fake();
        WindowsGpuContext context = Open();
        _angle.Failing.Add(step);

        context.Dispose();

        context.CleanupFailed.Should().BeTrue();
        Device.IsDisposed.Should().BeTrue("every later release still runs");
    }

    [Fact]
    public void FailedSurfaceReleasesAccumulateAcrossTheLifetime()
    {
        using TestLayer t = Fake();
        WindowsGpuContext context = Open();
        _angle.FailDestroySurface = true;
        context.AttachWindow(new Win32WindowReference(new Win32WindowState { Window = 0x77 }));
        context.CleanupFailed.Should().BeTrue("the replaced pbuffer was not destroyed");

        _angle.FailDestroySurface = false;
        context.Dispose();

        context.CleanupFailed.Should().BeTrue("a later clean teardown does not clear an earlier failure");
    }

    [Fact]
    public void AttachWindowSwapsTheWindowSurfaceInAndDestroysThePbuffer()
    {
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();
        nint pbuffer = _angle.Pbuffer;

        context.AttachWindow(new Win32WindowReference(new Win32WindowState { Window = 0x77 }));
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
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();
        nint pbuffer = _angle.Pbuffer;
        _angle.FailWindowCurrent = true;

        Action attach = () => context.AttachWindow(new Win32WindowReference(new Win32WindowState { Window = 0x77 }));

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
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();
        _angle.Failing.Add("CreateWindowSurface");

        Action attach = () => context.AttachWindow(new Win32WindowReference(new Win32WindowState { Window = 0x77 }));

        attach.Should().Throw<InvalidOperationException>().WithMessage("ANGLE could not create the window presentation surface; EGL error 0x300C.");
        _angle.DestroyedSurfaces.Should().BeEmpty();
    }

    [Fact]
    public void ThePresentationTextureIsReallocatedOnlyWhenTheSizeChanges()
    {
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();

        context.CreatePresentationTarget(64, 48).Dispose();
        context.CreatePresentationTarget(64, 48).Dispose();

        FakeGpuTexture first = Device.Created.Single();
        nint firstSurface = _angle.TextureSurfaces.Single();
        context.Presentation.Should().BeSameAs(first.State);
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
        context.Presentation.Should().BeSameAs(second.State);
        _angle.CurrentSurfaces.Where(surface => surface == _angle.TextureSurfaces[1]).Should().ContainSingle();
        _skia.Framebuffers.Should().Equal(new SKSizeI(64, 48), new SKSizeI(64, 48), new SKSizeI(80, 60));
    }

    [Fact]
    public void APresentationSurfaceThatCannotBeCreatedReleasesItsTexture()
    {
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();
        _angle.Failing.Add("CreateTextureSurface");

        Action target = () => context.CreatePresentationTarget(64, 48);

        target.Should().Throw<InvalidOperationException>().WithMessage("ANGLE could not create the owned D3D11 composition surface.");
        Device.Created.Single().IsDisposed.Should().BeTrue();
        ((Func<Handle>)(() => context.Presentation)).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void AFramebufferSkiaCannotWrapIsRefused()
    {
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();
        _skia.FramebufferFails = true;

        ((Action)(() => context.CreateWindowTarget(32, 32))).Should().Throw<InvalidOperationException>().WithMessage("Skia could not create the ANGLE window framebuffer.");
        ((Action)(() => context.CreatePresentationTarget(32, 32))).Should().Throw<InvalidOperationException>().WithMessage("Skia could not wrap the composition framebuffer.");
    }

    [Fact]
    public void DrawTextureImportsBindsDrawsAndReleasesTheImage()
    {
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();
        FakeGpuTexture texture = _adapters.NewTexture(32, 16, GpuFormat.Bgra8);
        using var target = SKSurface.Create(new SKImageInfo(64, 64));

        context.DrawTexture(texture.State, target.Canvas, SKRect.Create(32, 16), SKRect.Create(64, 64));

        _angle.ImportedTextures.Should().Equal(texture.NativePointer);
        _skia.Textures.Should().Equal(new FakeSkiaGpu.DrawnTexture(7, 32, 16));
        _skia.Flushes.Should().Be(1, "the draw is submitted while the texture is still bound");
        _skia.FlushesAndWaits.Should().Be(0, "nothing waits for the GPU");
        _angle.Finishes.Should().Be(0);
        _angle.DeletedTextures.Should().Equal(7u);
        _angle.DestroyedImages.Should().Equal(_angle.Images.Single());
        context.CleanupFailed.Should().BeFalse();
    }

    [Fact]
    public void ATextureThatCannotBeBoundIsReleasedAndRefused()
    {
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();
        _angle.GlErrorCode = 0x0500;
        using var target = SKSurface.Create(new SKImageInfo(8, 8));

        Action draw = () => context.DrawTexture(_adapters.NewTexture(8, 8, GpuFormat.Rgba8).State, target.Canvas, SKRect.Create(8, 8), SKRect.Create(8, 8));

        draw.Should().Throw<InvalidOperationException>().WithMessage("ANGLE could not bind the owned browser texture.");
        _skia.Textures.Should().BeEmpty();
        _angle.Finishes.Should().Be(0);
        _angle.DeletedTextures.Should().Equal(7u);
        _angle.DestroyedImages.Should().ContainSingle();
    }

    [Fact]
    public void ATextureSkiaCannotWrapIsReleasedAndRefused()
    {
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();
        _skia.TextureFails = true;
        using var target = SKSurface.Create(new SKImageInfo(8, 8));

        Action draw = () => context.DrawTexture(_adapters.NewTexture(8, 8, GpuFormat.Rgba8).State, target.Canvas, SKRect.Create(8, 8), SKRect.Create(8, 8));

        draw.Should().Throw<InvalidOperationException>().WithMessage("Skia could not wrap the owned browser texture.");
        _skia.FlushesAndWaits.Should().Be(0);
        _angle.DestroyedImages.Should().ContainSingle();
    }

    [Fact]
    public void ATextureThatCannotBeImportedIsAnEglError()
    {
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();
        _angle.Failing.Add("CreateTextureImage");
        using var target = SKSurface.Create(new SKImageInfo(8, 8));

        Action draw = () => context.DrawTexture(_adapters.NewTexture(8, 8, GpuFormat.Rgba8).State, target.Canvas, SKRect.Create(8, 8), SKRect.Create(8, 8));

        draw.Should().Throw<InvalidOperationException>().WithMessage("ANGLE could not import the owned browser D3D11 texture; EGL error 0x300C.");
        _angle.Finishes.Should().Be(0);
    }

    [Fact]
    public void ThePresentationIsBoundOnceAndBoundAgainOnlyWhenItIsReallocated()
    {
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();
        using var screen = SKSurface.Create(new SKImageInfo(80, 60));
        context.CreatePresentationTarget(64, 48).Dispose();

        context.DrawPresentation(screen.Canvas, screen.Canvas.LocalClipBounds);
        context.DrawPresentation(screen.Canvas, screen.Canvas.LocalClipBounds);

        _angle.ImportedTextures.Should().Equal(Device.Created[0].NativePointer);
        _angle.DestroyedImages.Should().BeEmpty();
        context.CreatePresentationTarget(80, 60).Dispose();
        _angle.DestroyedImages.Should().Equal(_angle.Images[0]);
        context.DrawPresentation(screen.Canvas, screen.Canvas.LocalClipBounds);
        _angle.ImportedTextures.Should().Equal(Device.Created[0].NativePointer, Device.Created[1].NativePointer);
        _skia.Textures.Should().Equal(new FakeSkiaGpu.DrawnTexture(7, 64, 48), new FakeSkiaGpu.DrawnTexture(7, 64, 48), new FakeSkiaGpu.DrawnTexture(7, 80, 60));
        _skia.FlushesAndWaits.Should().Be(0);
        _angle.Finishes.Should().Be(0);
    }

    [Fact]
    public void DisposeReleasesThePresentationsBinding()
    {
        using TestLayer t = Fake();
        WindowsGpuContext context = Open();
        using var screen = SKSurface.Create(new SKImageInfo(64, 48));
        context.CreatePresentationTarget(64, 48).Dispose();
        context.DrawPresentation(screen.Canvas, screen.Canvas.LocalClipBounds);

        context.Dispose();

        _angle.DestroyedImages.Should().Equal(_angle.Images.Single());
        _angle.DeletedTextures.Should().Equal(7u);
        context.CleanupFailed.Should().BeFalse();
    }

    [Fact]
    public void AnImportDeviceIsCreatedOnTheAdapterWithTheDevicesLuid()
    {
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();

        Handle import = WindowsGpuContext.CreateDeviceOnAdapterOf(context.Device);

        import.Should().BeSameAs(_adapters.Created[1].State);
        _adapters.CreateAttempts.Should().Equal(0u, 0u);
    }

    [Fact]
    public void AnImportDeviceWithNoAdapterOfTheLuidIsRefusedWithItsHresult()
    {
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();
        Device.Adapter = Hardware with { Luid = 0x2_0000_0001 };

        Action create = () => WindowsGpuContext.CreateDeviceOnAdapterOf(context.Device);

        create.Should().Throw<InvalidOperationException>().WithMessage("No second D3D11 device could be created on the compositor's adapter (luid=0x0000000200000001): HRESULT 0x887A0002.");
    }

    [Fact]
    public void TheAdapterIsDescribedWithItsPciIdentifiers()
    {
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();

        context.DescribeAdapter().Should().Be("Fake GPU; vendor=0x10DE; device=0x2204");
    }

    [Fact]
    public void TheOrbsParticleSpriteIsAnOffscreenSurfaceOnTheContextsSkia()
    {
        // The sprite's size is the orb's, checked once for every system (DesktopRunTests); here only where it is made.
        using TestLayer t = Fake();
        using WindowsGpuContext context = Open();

        using (OrbScene scene = OrbScene.Create(context.CreateSurface))
        {
            _skia.Surfaces.Should().ContainSingle("the orb's sprite surface is made on this context's Skia");
        }

        _angle.Calls.Should().Contain("MakeCurrent", "the surface is created on the current context");
    }

    private static WindowsGpuContext Open() => WindowsGpuContext.Create();

    /// <summary>Begins the test's layer with this test's adapters, ANGLE and Skia as the GPU services.</summary>
    private TestLayer Fake() => _adapters.Use(TestLookup.Begin(Unfaked.Fail)).Use<IAngle>(_angle).Use<ISkiaGpu>(_skia);
}
