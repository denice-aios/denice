// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Settings;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The browser frame import's own logic against devices with no GPU: the layout check, reusing or making again each of the
/// layer's pictures on the import device (shareable, opened once on the draw device through a handle closed at once), and
/// the completion loop with its deadline, termination and device-loss outcomes on a fake clock. Not hardware
/// tests: they run on every Windows leg. Each test fakes the GPU, the clock and the environment (whose fail-fast throws)
/// on its own layer (<see cref="Fake"/>).
/// </summary>
public sealed class WindowsSharedFrameTests
{
    private const nint Handle = 0x5500;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(3);
    private readonly FakeTimeProvider _clock = new();
    private readonly FakeGraphicsAdapters _gpu = new();
    private readonly FakeGpuDevice _device;
    private readonly FakeGpuDevice _draw;
    private readonly FakeGpuFence _fence = new();

    public WindowsSharedFrameTests()
    {
        _device = _gpu.NewDevice();
        _draw = _gpu.NewDevice();
        _device.Fences = () => _fence;
    }

    [Fact]
    public void ACopyReturnsOnceTheCompletionQuerySignalsDone()
    {
        using TestLayer t = Fake();
        using WindowsSharedFrame frame = NewFrame();
        _fence.Returns(1, 1, 0);

        Copy(frame, 64, 48);

        _device.OpenedHandles.Should().Equal(Handle);
        _device.Copies.Should().Equal(new FakeGpuDevice.TextureCopy(_gpu.Of<FakeGpuTexture>(frame.Picture(0)!.Import), _device.Opened.Single()));
        _device.Opened.Single().IsDisposed.Should().BeTrue("the opened reference to CEF's texture is released after the copy");
        _fence.Signals.Should().Be(1);
        _fence.Polls.Should().Be(3);
    }

    [Fact]
    public void ACopyStillPendingPastTheDeadlineEndsTheProcess()
    {
        using TestLayer t = Fake();
        using WindowsSharedFrame frame = NewFrame();
        _fence.Returns(1);
        _fence.OnPoll = () => _clock.Advance(TimeSpan.FromSeconds(1));

        Action copy = () => Copy(frame, 64, 48);

        copy.Should().Throw<FakeFailFastException>().WithMessage("The browser GPU frame copy was still pending after 3 s (browser.gpuCopyTimeoutSeconds) on a live D3D11 device.");
        _fence.Polls.Should().Be(4, "three seconds is still within the deadline; four is past it");
    }

    [Fact]
    public void AnUnexplainedQueryFailureOnALiveDeviceEndsTheProcess()
    {
        using TestLayer t = Fake();
        using WindowsSharedFrame frame = NewFrame();
        _fence.Returns(unchecked((int)0x80004005));

        Action copy = () => Copy(frame, 64, 48);

        copy.Should().Throw<FakeFailFastException>().WithMessage("The browser GPU frame copy's completion query failed with 0x80004005 on a live D3D11 device.");
    }

    [Fact]
    public void ARemovedDeviceIsAnOrdinaryError()
    {
        using TestLayer t = Fake();
        using WindowsSharedFrame frame = NewFrame();
        _fence.Returns(1);
        _device.RemovedReason = unchecked((int)0x887A0006);

        Action copy = () => Copy(frame, 64, 48);

        copy.Should().Throw<IOException>().WithMessage("The D3D11 device was removed or reset; the browser GPU frame is invalid.");
    }

    [Theory]
    [InlineData(80, 48, 1, 1, 1, (int)GpuFormat.Bgra8)]
    [InlineData(64, 60, 1, 1, 1, (int)GpuFormat.Bgra8)]
    [InlineData(64, 48, 2, 1, 1, (int)GpuFormat.Bgra8)]
    [InlineData(64, 48, 1, 2, 1, (int)GpuFormat.Bgra8)]
    [InlineData(64, 48, 1, 1, 4, (int)GpuFormat.Bgra8)]
    [InlineData(64, 48, 1, 1, 1, (int)GpuFormat.Nv12)]
    [InlineData(64, 48, 1, 1, 1, (int)GpuFormat.Other)]
    public void ATextureWhoseLayoutIsNotTheReportedSingleRgbaImageIsRefused(int width, int height, int arraySize, int mipLevels, int samples, int format)
    {
        using TestLayer t = Fake();
        using WindowsSharedFrame frame = NewFrame();
        _device.SharedLayout = new GpuTextureLayout((uint)width, (uint)height, (GpuFormat)format, (uint)arraySize, (uint)mipLevels, (uint)samples);

        Action copy = () => Copy(frame, 64, 48);

        copy.Should().Throw<InvalidOperationException>().WithMessage("CEF supplied an unsupported D3D11 browser texture layout.");
        _device.Copies.Should().BeEmpty();
        _device.Created.Should().BeEmpty();
        _device.Opened.Single().IsDisposed.Should().BeTrue();
    }

    [Theory]
    [InlineData(0, 48)]
    [InlineData(64, 0)]
    [InlineData(-1, 48)]
    public void NonPositiveDimensionsAreRefusedBeforeTheTextureIsOpened(int width, int height)
    {
        using TestLayer t = Fake();
        using WindowsSharedFrame frame = NewFrame();
        Action copy = () => Copy(frame, width, height);

        copy.Should().Throw<ArgumentException>().WithMessage("CEF supplied an invalid shared texture or dimensions.*");
        _device.OpenedHandles.Should().BeEmpty();
    }

    [Fact]
    public void APictureIsReusedUntilTheSizeOrFormatChanges()
    {
        using TestLayer t = Fake();
        using WindowsSharedFrame frame = NewFrame();
        Copy(frame, 64, 48);
        WindowsPicture first = frame.Picture(0)!;
        Copy(frame, 64, 48);
        frame.Picture(0).Should().BeSameAs(first);
        FakeGpuTexture firstImport = _device.Created.Single();
        firstImport.State.Should().BeSameAs(first.Import);
        firstImport.Layout.Should().Be(new GpuTextureLayout(64, 48, GpuFormat.Bgra8, 1, 1, 1));
        _device.CreatedUses.Single().Should().Be(GpuTextureUse.ShaderResource | GpuTextureUse.RenderTarget | GpuTextureUse.Shared);

        _device.SharedLayout = new GpuTextureLayout(64, 48, GpuFormat.Rgba8, 1, 1, 1);
        Copy(frame, 64, 48);
        _device.SharedLayout = new GpuTextureLayout(80, 60, GpuFormat.Rgba8, 1, 1, 1);
        Copy(frame, 80, 60);

        _device.Created.Should().HaveCount(3);
        _device.Created.Take(2).Should().OnlyContain(texture => texture.IsDisposed);
        _draw.Opened.Should().HaveCount(3, "the draw device opens each picture once");
        _draw.Opened.Take(2).Should().OnlyContain(texture => texture.IsDisposed);
        frame.Picture(0)!.Import.Should().BeSameAs(_device.Created[2].State);
        frame.Picture(0)!.Drawn.Should().BeSameAs(_draw.Opened[2].State);
        _device.Copies.Select(copy => copy.Destination).Should().Equal(firstImport, firstImport, _device.Created[1], _device.Created[2]);
    }

    [Fact]
    public void EachPictureIsOpenedOnTheDrawDeviceThroughAHandleClosedAtOnce()
    {
        using TestLayer t = Fake();
        using WindowsSharedFrame frame = NewFrame();

        Copy(frame, 64, 48);
        frame.Copy(1, new BorrowedTexture(Handle), 64, 48);

        _device.Created.Should().HaveCount(2, "each of the layer's pictures has its own texture");
        _draw.OpenedHandles.Should().HaveCount(2).And.OnlyHaveUniqueItems();
        _gpu.ClosedHandles.Should().Equal(_draw.OpenedHandles);
        frame.Picture(1)!.Drawn.Should().BeSameAs(_draw.Opened[1].State);
        frame.Picture(2).Should().BeNull();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public void APictureOutsideTheLayersIsRefused(int picture)
    {
        using TestLayer t = Fake();
        using WindowsSharedFrame frame = NewFrame();

        Action copy = () => frame.Copy(picture, new BorrowedTexture(Handle), 64, 48);

        copy.Should().Throw<ArgumentOutOfRangeException>();
        _device.OpenedHandles.Should().BeEmpty();
    }

    [Fact]
    public void NoPictureExistsBeforeTheFirstFrame()
    {
        using TestLayer t = Fake();
        using WindowsSharedFrame frame = NewFrame();

        Enumerable.Range(0, 3).Select(frame.Picture).Should().OnlyContain(picture => picture == null);
    }

    [Fact]
    public void DisposeReleasesThePicturesOnBothDevicesAndTheFenceButNotTheBorrowedDevices()
    {
        using TestLayer t = Fake();
        using WindowsSharedFrame frame = NewFrame();
        Copy(frame, 64, 48);

        frame.Dispose();

        _device.Created.Single().IsDisposed.Should().BeTrue();
        _draw.Opened.Single().IsDisposed.Should().BeTrue();
        _fence.IsDisposed.Should().BeTrue();
        _device.IsDisposed.Should().BeFalse();
        _draw.IsDisposed.Should().BeFalse();
    }

    private static void Copy(WindowsSharedFrame frame, int width, int height) => frame.Copy(0, new BorrowedTexture(Handle), width, height);

    /// <summary>
    /// Begins the test's layer with this test's GPU and clock, an environment whose fail-fast throws (reached through the
    /// browser GPU copy termination), a faked per-user data
    /// folder (<see cref="FakeUserDataFolder"/>; the override below reads the settings.yaml provider to tell whether the read
    /// value changed), and the browser's GPU copy deadline (browser.gpuCopyTimeoutSeconds) at <see cref="Deadline"/>.
    /// </summary>
    private TestLayer Fake() => _gpu.Use(FakeUserDataFolder.Use(TestLookup.Begin(Unfaked.Fail))).Use<TimeProvider>(_clock).Use<IEnvironment>(FakeEnvironment.ForHost())
        .Shared<IBrowserGpuCopyTermination>(_ => new BrowserGpuCopyTermination())
        .Settings(s => s.Override(BrowserSettings.GpuCopyTimeout, Deadline));

    private WindowsSharedFrame NewFrame() => new(_device.State, _draw.State);
}
