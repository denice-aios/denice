// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Recording;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The recorder's CUDA context logic against a driver with no GPU: device matching, the context stack, transfer cleanup,
/// device-frame ownership states, the outstanding-frame count and the teardown guards. Not hardware tests.
/// </summary>
public sealed class LinuxCudaContextTests : IDisposable
{
    private readonly FakeEglGraphics _egl = new();
    private readonly FakeCudaDriver _driver = new();
    private readonly LinuxGpuContext _graphics;
    private readonly LinuxOwnedTexture _texture;

    public LinuxCudaContextTests()
    {
        _graphics = _egl.Open();
        _texture = LinuxOwnedTexture.Create(_graphics, 16, 8);
    }

    public void Dispose()
    {
        _texture.Dispose();
        _graphics.Dispose();
        _egl.Dispose();
    }

    [Fact]
    public void TheContextIsCreatedOnTheDeviceOfTheCurrentGlContext()
    {
        using LinuxCudaContext cuda = LinuxCudaContext.Create(_graphics, _driver);

        cuda.Context.Should().Be(FakeCudaDriver.ContextObject);
        _driver.Calls.Should().Equal("Initialize", "GetGlDevices", "LoadGstCuda", "NewContext");
        cuda.OutstandingFrames.Should().Be(0);
    }

    [Fact]
    public void ADriverFailureNamesTheOperationAndItsStatus()
    {
        _driver.Statuses["Initialize"] = 100;

        Action create = () => LinuxCudaContext.Create(_graphics, _driver);

        create.Should().Throw<InvalidOperationException>().WithMessage("CUDA could not initialize the CUDA driver; driver status 100.");
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(2u)]
    public void RecordingNeedsExactlyOneDeviceMatchingTheCompositor(uint devices)
    {
        _driver.DeviceCount = devices;

        Action create = () => LinuxCudaContext.Create(_graphics, _driver);

        create.Should().Throw<NotSupportedException>().WithMessage("CUDA recording requires one device matching the compositor GL context.");
    }

    [Fact]
    public void ADriverWithoutGstreamersApiOrAContextIsNotSupported()
    {
        _driver.GstCudaLoads = false;
        Action noBinding = () => LinuxCudaContext.Create(_graphics, _driver);
        noBinding.Should().Throw<NotSupportedException>().WithMessage("The host CUDA driver does not provide GStreamer's required API.");

        _driver.GstCudaLoads = true;
        _driver.NewContextResult = 0;
        Action noContext = () => LinuxCudaContext.Create(_graphics, _driver);
        noContext.Should().Throw<NotSupportedException>().WithMessage("GStreamer could not create the compositor's CUDA context.");
    }

    [Fact]
    public void ACopyOwnsOneDeviceFrameAndReleasesTheTextureAndTheContextStack()
    {
        using LinuxCudaContext cuda = LinuxCudaContext.Create(_graphics, _driver);
        _driver.Calls.Clear();

        LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(_texture);

        _driver.Calls.Should().Equal("Push", "RegisterImage", "Map", "MappedArray", "Allocate", "CopyArrayToDevice", "Synchronize", "Unmap", "Unregister", "Pop");
        cuda.OutstandingFrames.Should().Be(1);
        (frame.Width, frame.Height, frame.Context).Should().Be((16, 8, FakeCudaDriver.ContextObject));
        _driver.Live.Should().Equal(frame.Pointer);
        _texture.IsRetained.Should().BeFalse("the texture lease ends once the copy completed");
        _driver.StackDepth.Should().Be(0);

        frame.Dispose();
        cuda.OutstandingFrames.Should().Be(0);
        _driver.Live.Should().BeEmpty();
        frame.Pointer.Should().Be(0);
    }

    [Fact]
    public void AFailedCopyCleansUpItsTransferAndTheNextFrameCopies()
    {
        using LinuxCudaContext cuda = LinuxCudaContext.Create(_graphics, _driver);
        _driver.Statuses["CopyArrayToDevice"] = 1;

        Action copy = () => cuda.CopyTexture(_texture);

        copy.Should().Throw<InvalidOperationException>().WithMessage("CUDA could not copy the texture into CUDA storage; driver status 1.");
        _driver.Live.Should().BeEmpty("the incomplete allocation is freed");
        _texture.IsRetained.Should().BeFalse();
        cuda.OutstandingFrames.Should().Be(0);
        _driver.Statuses.Clear();
        using LinuxCudaContext.DeviceFrame next = cuda.CopyTexture(_texture);
        cuda.OutstandingFrames.Should().Be(1);
    }

    [Fact]
    public void ATransferWhoseCleanupFailsStaysPendingAndBlocksFurtherFrames()
    {
        LinuxCudaContext cuda = LinuxCudaContext.Create(_graphics, _driver);
        _driver.Statuses["Allocate"] = 2;
        _driver.Statuses["Unmap"] = 3;

        Action copy = () => cuda.CopyTexture(_texture);

        copy.Should().Throw<InvalidOperationException>().WithMessage("CUDA could not unmap the composition texture; driver status 3.");
        _texture.IsRetained.Should().BeTrue("a transfer that could not unmap keeps its texture");
        _driver.Statuses.Clear();
        Action next = () => cuda.CopyTexture(_texture);
        next.Should().Throw<InvalidOperationException>().WithMessage("A prior CUDA transfer requires cleanup before another frame.");

        cuda.Dispose();
        _texture.IsRetained.Should().BeFalse("teardown drains the pending transfer");
        _driver.ContextsReleased.Should().Be(1);
    }

    [Fact]
    public void ADeviceFrameIsFreedOnlyOnceItsOwnerAndEveryNativeReferenceHaveReleasedIt()
    {
        using LinuxCudaContext cuda = LinuxCudaContext.Create(_graphics, _driver);
        LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(_texture);

        // A held frame is wrapped again for each held slot while its owner keeps it.
        frame.BeginNativeOwnership();
        frame.BeginNativeOwnership();
        frame.Dispose();

        frame.IsNativeOwned.Should().BeTrue();
        cuda.OutstandingFrames.Should().Be(1, "GStreamer still holds two references");
        frame.ReleaseNativeOwnership();
        cuda.OutstandingFrames.Should().Be(1);

        frame.ReleaseNativeOwnership();

        frame.IsNativeOwned.Should().BeFalse();
        cuda.OutstandingFrames.Should().Be(0);
        _driver.Live.Should().BeEmpty();
        frame.Dispose();
        Action released = frame.BeginNativeOwnership;
        released.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public void AFrameGstreamerReleasedStaysAllocatedWhileItsOwnerHoldsIt()
    {
        using LinuxCudaContext cuda = LinuxCudaContext.Create(_graphics, _driver);
        LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(_texture);
        frame.BeginNativeOwnership();

        frame.ReleaseNativeOwnership();

        cuda.OutstandingFrames.Should().Be(1, "the owner still holds the frame");
        frame.Dispose();
        cuda.OutstandingFrames.Should().Be(0);
        _driver.Live.Should().BeEmpty();
    }

    [Fact]
    public void ACancelledHandOverReturnsTheFrameToItsOwner()
    {
        using LinuxCudaContext cuda = LinuxCudaContext.Create(_graphics, _driver);
        LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(_texture);
        frame.BeginNativeOwnership();

        frame.CancelNativeOwnership();
        frame.Dispose();

        cuda.OutstandingFrames.Should().Be(0);
    }

    [Fact]
    public void TheFirstNativeReleaseFailureIsKeptForFinalization()
    {
        using LinuxCudaContext cuda = LinuxCudaContext.Create(_graphics, _driver);
        using LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(_texture);
        var first = new InvalidOperationException("first");

        frame.RecordReleaseFailure(first);
        frame.RecordReleaseFailure(new InvalidOperationException("second"));

        cuda.ReleaseFailure.Should().BeSameAs(first);
        Action copy = () => cuda.CopyTexture(_texture);
        copy.Should().Throw<InvalidOperationException>().WithMessage("A prior CUDA transfer requires cleanup before another frame.");
    }

    [Fact]
    public void TeardownWithAnOutstandingFrameIsRefused()
    {
        LinuxCudaContext cuda = LinuxCudaContext.Create(_graphics, _driver);
        LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(_texture);

        Action dispose = cuda.Dispose;

        dispose.Should().Throw<InvalidOperationException>().WithMessage("CUDA context teardown requires released frames and a valid context stack.");
        _driver.ContextsReleased.Should().Be(0);
        frame.Dispose();
        cuda.Dispose();
        cuda.Dispose();
        _driver.ContextsReleased.Should().Be(1);
        Action context = () => _ = cuda.Context;
        context.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public void ACorruptedContextStackRetainsEverythingUntilProcessTeardown()
    {
        Exception? copyFailure = null;
        Exception? nextFailure = null;

        // The context is disposed by its using declaration; after a corrupted stack that disposal refuses, which is the
        // failure the outer assertion expects. Inner failures are recorded, never thrown, so the refusal cannot mask them.
        InvalidOperationException teardownFailure = Assert.Throws<InvalidOperationException>(() =>
        {
            using LinuxCudaContext cuda = LinuxCudaContext.Create(_graphics, _driver);
            _driver.PopReturnsAnotherContext = true;
            copyFailure = Record.Exception(() => cuda.CopyTexture(_texture));
            nextFailure = Record.Exception(() => cuda.CopyTexture(_texture));
        });

        copyFailure!.Message.Should().Be("GStreamer could not restore the preceding CUDA context.");
        nextFailure!.Message.Should().Be("A prior CUDA transfer requires cleanup before another frame.");
        teardownFailure.Message.Should().Be("CUDA context teardown requires released frames and a valid context stack.");
        _driver.ContextsReleased.Should().Be(0);
    }
}
