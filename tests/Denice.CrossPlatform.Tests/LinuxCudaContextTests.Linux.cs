// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;
using Denice.CrossPlatform.Linux.Recording;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The recorder's CUDA context logic against a driver with no GPU: device matching, the context stack, transfer cleanup,
/// device-frame ownership states, the outstanding-frame count and the teardown guards. Not hardware tests.
/// </summary>
public sealed class LinuxCudaContextTests
{
    private readonly FakeEglGraphics _egl = new();
    private readonly FakeCudaDriver _driver = new();

    [Fact]
    public void TheContextIsCreatedOnTheDeviceOfTheCurrentGlContext()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        using LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);

        cuda.Context.Should().Be(FakeCudaDriver.ContextObject);
        _driver.Calls.Should().Equal(["Initialize", "GetGlDevices", "LoadGstCuda", "NewContext", "Push", "CreateStream", "Pop"], "the copy stream is opened once, with the new context pushed");
        cuda.OutstandingFrames.Should().Be(0);
    }

    [Fact]
    public void ADriverFailureNamesTheOperationAndItsStatus()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        _driver.Statuses["Initialize"] = 100;

        Action create = () => LinuxCudaContext.Create(graphics);

        create.Should().Throw<InvalidOperationException>().WithMessage("CUDA could not initialize the CUDA driver; driver status 100.");
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(2u)]
    public void RecordingNeedsExactlyOneDeviceMatchingTheCompositor(uint devices)
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        _driver.DeviceCount = devices;

        Action create = () => LinuxCudaContext.Create(graphics);

        create.Should().Throw<NotSupportedException>().WithMessage("CUDA recording requires one device matching the compositor GL context.");
    }

    [Fact]
    public void ADriverWithoutGstreamersApiOrAContextIsNotSupported()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        _driver.GstCudaLoads = false;
        Action noBinding = () => LinuxCudaContext.Create(graphics);
        noBinding.Should().Throw<NotSupportedException>().WithMessage("The host CUDA driver does not provide GStreamer's required API.");

        _driver.GstCudaLoads = true;
        _driver.NewContextResult = 0;
        Action noContext = () => LinuxCudaContext.Create(graphics);
        noContext.Should().Throw<NotSupportedException>().WithMessage("GStreamer could not create the compositor's CUDA context.");
    }

    [Fact]
    public void ACopyIsQueuedOnTheStreamWithoutWaitingAndOwnsOneDeviceFrame()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        using LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);
        _driver.Calls.Clear();

        LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(texture);

        _driver.Calls.Should().Equal("Push", "RegisterImage", "Map", "MappedArray", "Allocate", "CopyArrayToDeviceAsync", "Unmap", "CreateEvent", "RecordEvent", "Pop");
        cuda.OutstandingFrames.Should().Be(1);
        (frame.Width, frame.Height, frame.Context).Should().Be((16, 8, FakeCudaDriver.ContextObject));
        _driver.Live.Should().Equal(frame.Pointer);
        _driver.StackDepth.Should().Be(0);
        _driver.Calls.Clear();
        cuda.IsCopied(frame).Should().BeTrue();
        _driver.Calls.Should().Equal("Push", "QueryEvent", "Pop");
        frame.CopyEvent.Should().BeNull("a finished copy's event returns to the pool");
        ulong storage = frame.Pointer;
        _driver.Calls.Clear();

        frame.Dispose();

        cuda.OutstandingFrames.Should().Be(0);
        frame.Pointer.Should().Be(0);
        _driver.Calls.Should().Equal(["Push", "Pop"], "a released frame's storage goes back to the pool with no CUDA wait");
        _driver.Live.Should().Equal(storage);
        using LinuxCudaContext.DeviceFrame next = cuda.CopyTexture(texture);
        next.Pointer.Should().Be(storage, "the pooled storage is reused");
        _driver.Calls.Should().NotContain("Allocate");
    }

    [Fact]
    public void TheStoragePoolHoldsAtMostTheFrameCapacity()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        using LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);
        var frames = Enumerable.Range(0, LinuxCudaContext.FrameCapacity).Select(_ => cuda.CopyTexture(texture)).ToList();

        Action another = () => cuda.CopyTexture(texture);

        another.Should().Throw<InvalidOperationException>().WithMessage("All 6 recording device frames are in use.");
        LinuxCudaContext.FrameCapacity.Should().Be(6);
        _driver.Live.Should().HaveCount(6);
        frames.ForEach(frame => frame.Dispose());
    }

    [Fact]
    public void ANewRecordingSizeFreesThePooledStorageAndAFrameOfTheOldSizeIsFreedOnRelease()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var small = LinuxOwnedTexture.Create(graphics, 16, 8);
        using var large = LinuxOwnedTexture.Create(graphics, 32, 16);
        using LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);
        LinuxCudaContext.DeviceFrame pooled = cuda.CopyTexture(small);
        LinuxCudaContext.DeviceFrame held = cuda.CopyTexture(small);
        _ = cuda.IsCopied(pooled);
        _ = cuda.IsCopied(held);
        pooled.Dispose();
        ulong old = held.Pointer;
        _driver.Calls.Clear();

        using LinuxCudaContext.DeviceFrame resized = cuda.CopyTexture(large);

        _driver.Calls.Should().ContainInOrder("Synchronize", "Free", "Allocate");
        _driver.Live.Should().BeEquivalentTo([old, resized.Pointer]);
        held.Dispose();
        _driver.Live.Should().Equal(resized.Pointer);
    }

    [Fact]
    public void AFrameReleasedBeforeItsCopyIsKnownDoneWaitsForThatCopy()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        using LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);
        LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(texture);
        _driver.Calls.Clear();

        frame.Dispose();

        _driver.Calls.Should().Equal("Push", "Synchronize", "Pop");
        _driver.Live.Should().ContainSingle("the storage is pooled, not freed");
    }

    [Fact]
    public void AFailedCopyUnmapsWaitsForTheStreamPoolsItsStorageAndTheNextFrameReusesIt()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        using LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);
        _driver.Statuses["CopyArrayToDeviceAsync"] = 1;
        _driver.Calls.Clear();

        Action copy = () => cuda.CopyTexture(texture);

        copy.Should().Throw<InvalidOperationException>().WithMessage("CUDA could not queue the texture copy into CUDA storage; driver status 1.");
        _driver.Calls.Should().ContainInOrder("Unmap", "Synchronize");
        _driver.Calls.Should().NotContain("Free", "the storage goes back to the pool");
        cuda.OutstandingFrames.Should().Be(0);
        _driver.Statuses.Clear();
        _driver.Calls.Clear();
        using LinuxCudaContext.DeviceFrame next = cuda.CopyTexture(texture);
        cuda.OutstandingFrames.Should().Be(1);
        _driver.Calls.Should().NotContain("Allocate");
    }

    [Fact]
    public void ACopyWhoseUnmapFailsBlocksFurtherFramesUntilTeardown()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);
        _driver.Statuses["Allocate"] = 2;
        _driver.Statuses["Unmap"] = 3;

        Action copy = () => cuda.CopyTexture(texture);

        copy.Should().Throw<InvalidOperationException>().WithMessage("CUDA could not allocate device-only recording storage; driver status 2.", "the copy's own failure is reported, not its cleanup's");
        _driver.Statuses.Clear();
        Action next = () => cuda.CopyTexture(texture);
        next.Should().Throw<InvalidOperationException>().WithMessage("A prior CUDA transfer requires cleanup before another frame.");

        cuda.Dispose();
        _driver.ContextsReleased.Should().Be(1);
    }

    [Fact]
    public void ACopyStillRunningIsNotCopiedAndAFailedCopyEventIsAFailure()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        using LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);
        using LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(texture);
        _driver.Statuses["QueryEvent"] = LinuxCudaContext.NotReady;

        cuda.IsCopied(frame).Should().BeFalse();
        frame.CopyEvent.Should().NotBeNull();
        _driver.Statuses["QueryEvent"] = 700;
        Action failed = () => cuda.IsCopied(frame);

        failed.Should().Throw<InvalidOperationException>().WithMessage("CUDA could not complete the texture copy; driver status 700.");
        _driver.StackDepth.Should().Be(0);
    }

    [Fact]
    public void TeardownUnregistersTheTextureFreesThePoolAndDestroysTheEventsAndTheStream()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);
        _driver.Calls.Should().EndWith(["NewContext", "Push", "CreateStream", "Pop"]);
        cuda.CopyTexture(texture).Dispose();
        _driver.Calls.Clear();

        cuda.Dispose();

        _driver.Calls.Should().Equal("Push", "Unregister", "Synchronize", "Free", "DestroyEvent", "DestroyStream", "Pop", "Release");
        _driver.Live.Should().BeEmpty("teardown frees the pooled storage");
    }

    [Fact]
    public void ADeviceFrameReturnsToThePoolOnlyOnceItsOwnerAndEveryNativeReferenceHaveReleasedIt()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        using LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);
        LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(texture);

        // GStreamer may wrap one frame more than once while its owner keeps it.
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
        frame.Pointer.Should().Be(0);
        frame.Dispose();
        Action released = frame.BeginNativeOwnership;
        released.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public void AFrameGstreamerReleasedStaysAllocatedWhileItsOwnerHoldsIt()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        using LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);
        LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(texture);
        frame.BeginNativeOwnership();

        frame.ReleaseNativeOwnership();

        cuda.OutstandingFrames.Should().Be(1, "the owner still holds the frame");
        frame.Dispose();
        cuda.OutstandingFrames.Should().Be(0);
        frame.Pointer.Should().Be(0);
    }

    [Fact]
    public void ACancelledHandOverReturnsTheFrameToItsOwner()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        using LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);
        LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(texture);
        frame.BeginNativeOwnership();

        frame.CancelNativeOwnership();
        frame.Dispose();

        cuda.OutstandingFrames.Should().Be(0);
    }

    [Fact]
    public void TheFirstNativeReleaseFailureIsKeptForFinalization()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        using LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);
        using LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(texture);
        var first = new InvalidOperationException("first");

        frame.RecordReleaseFailure(first);
        frame.RecordReleaseFailure(new InvalidOperationException("second"));

        cuda.ReleaseFailure.Should().BeSameAs(first);
        Action copy = () => cuda.CopyTexture(texture);
        copy.Should().Throw<InvalidOperationException>().WithMessage("A prior CUDA transfer requires cleanup before another frame.");
    }

    [Fact]
    public void TeardownWithAnOutstandingFrameIsRefused()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);
        LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(texture);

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
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        Exception? copyFailure = null;
        Exception? nextFailure = null;

        // The context is disposed by its using declaration; after a corrupted stack that disposal refuses, which is the
        // failure the outer assertion expects. Inner failures are recorded, never thrown, so the refusal cannot mask them.
        InvalidOperationException teardownFailure = Assert.Throws<InvalidOperationException>(() =>
        {
            using LinuxCudaContext cuda = LinuxCudaContext.Create(graphics);
            _driver.PopReturnsAnotherContext = true;
            copyFailure = Record.Exception(() => cuda.CopyTexture(texture));
            nextFailure = Record.Exception(() => cuda.CopyTexture(texture));
        });

        copyFailure!.Message.Should().Be("GStreamer could not restore the preceding CUDA context.");
        nextFailure!.Message.Should().Be("A prior CUDA transfer requires cleanup before another frame.");
        teardownFailure.Message.Should().Be("CUDA context teardown requires released frames and a valid context stack.");
        _driver.ContextsReleased.Should().Be(0);
    }
}
