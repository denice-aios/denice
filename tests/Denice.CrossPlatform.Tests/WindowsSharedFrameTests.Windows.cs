// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The browser frame import's own logic against a device with no GPU: the layout check, reusing or reallocating the owned
/// copy, and the completion loop with its deadline, termination and device-loss outcomes on a fake clock. Not hardware
/// tests: they run on every Windows leg.
/// </summary>
public sealed class WindowsSharedFrameTests : IDisposable
{
    private const nint Handle = 0x5500;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(3);
    private readonly FakeTimeProvider _clock = new();
    private readonly FakeGpuDevice _device = new();
    private readonly FakeGpuFence _fence = new();
    private readonly WindowsSharedFrame _frame;

    public WindowsSharedFrameTests()
    {
        _device.Fences = () => _fence;
        _frame = new WindowsSharedFrame(_device, Deadline, new BrowserGpuCopyTermination(FakeEnvironment.Create(SystemServicesBuilder.Real().Build().Environment.GetHomeDirectory())), _clock);
    }

    public void Dispose()
    {
        _frame.Dispose();
        _fence.Dispose();
        _device.Dispose();
    }

    [Fact]
    public void ACopyReturnsOnceTheCompletionQuerySignalsDone()
    {
        _fence.Returns(1, 1, 0);

        Copy(64, 48);

        _device.OpenedHandles.Should().Equal(Handle);
        _device.Copies.Should().Equal(new FakeGpuDevice.TextureCopy(_frame.Texture, _device.Opened.Single()));
        _device.Opened.Single().IsDisposed.Should().BeTrue("the opened reference to CEF's texture is released after the copy");
        _fence.Signals.Should().Be(1);
        _fence.Polls.Should().Be(3);
    }

    [Fact]
    public void ACopyStillPendingPastTheDeadlineEndsTheProcess()
    {
        _fence.Returns(1);
        _fence.OnPoll = () => _clock.Advance(TimeSpan.FromSeconds(1));

        Action copy = () => Copy(64, 48);

        copy.Should().Throw<FakeFailFastException>().WithMessage("The browser GPU frame copy was still pending after 3 s (browser.gpuCopyTimeoutSeconds) on a live D3D11 device.");
        _fence.Polls.Should().Be(4, "three seconds is still within the deadline; four is past it");
    }

    [Fact]
    public void AnUnexplainedQueryFailureOnALiveDeviceEndsTheProcess()
    {
        _fence.Returns(unchecked((int)0x80004005));

        Action copy = () => Copy(64, 48);

        copy.Should().Throw<FakeFailFastException>().WithMessage("The browser GPU frame copy's completion query failed with 0x80004005 on a live D3D11 device.");
    }

    [Fact]
    public void ARemovedDeviceIsAnOrdinaryError()
    {
        _fence.Returns(1);
        _device.RemovedReason = unchecked((int)0x887A0006);

        Action copy = () => Copy(64, 48);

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
        _device.SharedLayout = new GpuTextureLayout((uint)width, (uint)height, (GpuFormat)format, (uint)arraySize, (uint)mipLevels, (uint)samples);

        Action copy = () => Copy(64, 48);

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
        Action copy = () => Copy(width, height);

        copy.Should().Throw<ArgumentException>().WithMessage("CEF supplied an invalid shared texture or dimensions.*");
        _device.OpenedHandles.Should().BeEmpty();
    }

    [Fact]
    public void TheOwnedCopyIsReusedUntilTheSizeOrFormatChanges()
    {
        Copy(64, 48);
        IGpuTexture first = _frame.Texture;
        Copy(64, 48);
        _frame.Texture.Should().BeSameAs(first);
        _device.Created.Should().ContainSingle();
        first.Layout.Should().Be(new GpuTextureLayout(64, 48, GpuFormat.Bgra8, 1, 1, 1));
        _device.CreatedUses.Single().Should().Be(GpuTextureUse.ShaderResource | GpuTextureUse.RenderTarget);

        _device.SharedLayout = new GpuTextureLayout(64, 48, GpuFormat.Rgba8, 1, 1, 1);
        Copy(64, 48);
        _device.SharedLayout = new GpuTextureLayout(80, 60, GpuFormat.Rgba8, 1, 1, 1);
        Copy(80, 60);

        _device.Created.Should().HaveCount(3);
        _device.Created.Take(2).Should().OnlyContain(texture => texture.IsDisposed);
        _frame.Texture.Should().BeSameAs(_device.Created[2]);
        _device.Copies.Select(copy => copy.Destination).Should().Equal(first, first, _device.Created[1], _device.Created[2]);
    }

    [Fact]
    public void NoTextureExistsBeforeTheFirstFrame() =>
        ((Func<IGpuTexture>)(() => _frame.Texture)).Should().Throw<InvalidOperationException>().WithMessage("No browser GPU frame has arrived.");

    [Fact]
    public void DisposeReleasesTheCopyAndTheFenceButNotTheBorrowedDevice()
    {
        Copy(64, 48);

        _frame.Dispose();

        _device.Created.Single().IsDisposed.Should().BeTrue();
        _fence.IsDisposed.Should().BeTrue();
        _device.IsDisposed.Should().BeFalse();
    }

    [Fact]
    public void ACopyTimeoutMustBePositive()
    {
        var termination = new BrowserGpuCopyTermination(FakeEnvironment.Create(SystemServicesBuilder.Real().Build().Environment.GetHomeDirectory()));

        Action create = () => new WindowsSharedFrame(_device, TimeSpan.Zero, termination, _clock).Dispose();

        create.Should().Throw<ArgumentOutOfRangeException>();
    }

    private void Copy(int width, int height) => _frame.Copy(new BrowserGpuBuffer(Handle), width, height);
}
