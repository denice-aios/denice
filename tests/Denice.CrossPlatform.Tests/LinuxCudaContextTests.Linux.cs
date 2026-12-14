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
        using CudaScene scene = OpenScene();
        (LinuxCudaContext cuda, _) = scene;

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

        Action create = () => OpenCuda.Create(graphics);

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

        Action create = () => OpenCuda.Create(graphics);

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
        Action noBinding = () => OpenCuda.Create(graphics);
        noBinding.Should().Throw<NotSupportedException>().WithMessage("The host CUDA driver does not provide GStreamer's required API.");

        _driver.GstCudaLoads = true;
        _driver.NewContextResult = 0;
        Action noContext = () => OpenCuda.Create(graphics);
        noContext.Should().Throw<NotSupportedException>().WithMessage("GStreamer could not create the compositor's CUDA context.");
    }

    [Fact]
    public void ACopyIsQueuedOnTheStreamWithoutWaitingAndOwnsOneDeviceFrame()
    {
        using CudaScene scene = OpenScene();
        (LinuxCudaContext cuda, LinuxOwnedTexture texture) = scene;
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
        using CudaScene scene = OpenScene();
        (LinuxCudaContext cuda, LinuxOwnedTexture texture) = scene;
        var frames = Enumerable.Range(0, LinuxVideoEncoder.MaximumOutstandingFrames).Select(_ => cuda.CopyTexture(texture)).ToList();

        Action another = () => cuda.CopyTexture(texture);

        another.Should().Throw<InvalidOperationException>().WithMessage("All 6 recording device frames are in use.");
        LinuxVideoEncoder.MaximumOutstandingFrames.Should().Be(6);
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
        using var opened = new OpenCuda(graphics);
        LinuxCudaContext cuda = opened.Context;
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
        using CudaScene scene = OpenScene();
        (LinuxCudaContext cuda, LinuxOwnedTexture texture) = scene;
        LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(texture);
        _driver.Calls.Clear();

        frame.Dispose();

        _driver.Calls.Should().Equal("Push", "Synchronize", "Pop");
        _driver.Live.Should().ContainSingle("the storage is pooled, not freed");
    }

    [Fact]
    public void AFailedCopyUnmapsWaitsForTheStreamPoolsItsStorageAndTheNextFrameReusesIt()
    {
        using CudaScene scene = OpenScene();
        (LinuxCudaContext cuda, LinuxOwnedTexture texture) = scene;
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
        LinuxCudaContext cuda = OpenCuda.Create(graphics);
        _driver.Statuses["Allocate"] = 2;
        _driver.Statuses["Unmap"] = 3;

        Action copy = () => cuda.CopyTexture(texture);

        copy.Should().Throw<InvalidOperationException>().WithMessage("CUDA could not allocate device-only recording storage; driver status 2.", "the copy's own failure is reported, not its cleanup's");
        _driver.Statuses.Clear();
        Action next = () => cuda.CopyTexture(texture);
        next.Should().Throw<InvalidOperationException>().WithMessage("A prior CUDA transfer requires cleanup before another frame.");

        cuda.Dispose();
        cuda.CleanupFailure.Should().BeNull();
        _driver.ContextsReleased.Should().Be(1);
    }

    [Fact]
    public void ACopyStillRunningIsNotCopiedAndAFailedCopyEventIsAFailure()
    {
        using CudaScene scene = OpenScene();
        (LinuxCudaContext cuda, LinuxOwnedTexture texture) = scene;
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
        LinuxCudaContext cuda = OpenCuda.Create(graphics);
        _driver.Calls.Should().EndWith(["NewContext", "Push", "CreateStream", "Pop"]);
        cuda.CopyTexture(texture).Dispose();
        _driver.Calls.Clear();

        cuda.Dispose();

        _driver.Calls.Should().Equal("Push", "Unregister", "Synchronize", "Free", "DestroyEvent", "DestroyStream", "Pop", "Release");
        _driver.Live.Should().BeEmpty("teardown frees the pooled storage");
        cuda.CleanupFailure.Should().BeNull("a clean teardown reports no failure");
    }

    [Fact]
    public void AFailedTeardownStepIsRecordedNotThrownAndRetainsTheContextUntilATeardownSucceeds()
    {
        using TestLayer t = _egl.Begin();
        using LinuxGpuContext graphics = FakeEglGraphics.Open();
        t.Use<ICudaDriver>(_driver);
        using var texture = LinuxOwnedTexture.Create(graphics, 16, 8);
        LinuxCudaContext cuda = OpenCuda.Create(graphics);
        cuda.CopyTexture(texture).Dispose();
        _driver.Statuses["DestroyStream"] = 4;

        Action dispose = cuda.Dispose;

        dispose.Should().NotThrow();
        cuda.CleanupFailure.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("CUDA could not destroy the copy stream; driver status 4.");
        _driver.ContextsReleased.Should().Be(0, "a failed teardown keeps the context");
        _driver.StackDepth.Should().Be(0);
        _driver.Statuses.Clear();
        cuda.Dispose();
        cuda.CleanupFailure.Should().BeNull("the later teardown succeeded");
        _driver.ContextsReleased.Should().Be(1);
    }

    [Fact]
    public void ADeviceFrameReturnsToThePoolOnlyOnceItsOwnerAndEveryNativeReferenceHaveReleasedIt()
    {
        using CudaScene scene = OpenScene();
        (LinuxCudaContext cuda, LinuxOwnedTexture texture) = scene;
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
        using CudaScene scene = OpenScene();
        (LinuxCudaContext cuda, LinuxOwnedTexture texture) = scene;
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
        using CudaScene scene = OpenScene();
        (LinuxCudaContext cuda, LinuxOwnedTexture texture) = scene;
        LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(texture);
        frame.BeginNativeOwnership();

        frame.CancelNativeOwnership();
        frame.Dispose();

        cuda.OutstandingFrames.Should().Be(0);
    }

    [Fact]
    public void TheFirstNativeReleaseFailureIsKeptForFinalization()
    {
        using CudaScene scene = OpenScene();
        (LinuxCudaContext cuda, LinuxOwnedTexture texture) = scene;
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
        LinuxCudaContext cuda = OpenCuda.Create(graphics);
        LinuxCudaContext.DeviceFrame frame = cuda.CopyTexture(texture);

        cuda.Dispose();

        cuda.CleanupFailure.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("CUDA context teardown requires released frames and a valid context stack.");
        _driver.ContextsReleased.Should().Be(0);
        frame.Dispose();
        cuda.Dispose();
        cuda.Dispose();
        cuda.CleanupFailure.Should().BeNull();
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
        using var opened = new OpenCuda(graphics);
        LinuxCudaContext cuda = opened.Context;
        _driver.PopReturnsAnotherContext = true;

        Action copy = () => cuda.CopyTexture(texture);

        copy.Should().Throw<InvalidOperationException>().WithMessage("GStreamer could not restore the preceding CUDA context.");
        copy.Should().Throw<InvalidOperationException>().WithMessage("A prior CUDA transfer requires cleanup before another frame.");
        cuda.Dispose();
        cuda.CleanupFailure.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("CUDA context teardown requires released frames and a valid context stack.");
        _driver.ContextsReleased.Should().Be(0);
    }

    // The layer with this test's driver, the window's graphics, a 16x8 recorded texture and an open recording context on
    // them, released in the reverse order when the test's scope ends.
    private CudaScene OpenScene() => new(_egl, _driver);

    /// <summary>A test's open recording context on its graphics and texture, released in the reverse order.</summary>
    private sealed class CudaScene : IDisposable
    {
        private readonly TestLayer _layer;
        private readonly LinuxGpuContext _graphics;
        private readonly LinuxOwnedTexture _texture;
        private readonly OpenCuda _opened;

        /// <summary>Initializes a new instance of the <see cref="CudaScene"/> class.</summary>
        /// <param name="egl">The test's GPU.</param>
        /// <param name="driver">The test's CUDA driver.</param>
        internal CudaScene(FakeEglGraphics egl, FakeCudaDriver driver)
        {
            _layer = egl.Begin();
            _graphics = FakeEglGraphics.Open();
            _layer.Use<ICudaDriver>(driver);
            _texture = LinuxOwnedTexture.Create(_graphics, 16, 8);
            _opened = new OpenCuda(_graphics);
        }

        /// <summary>Gives the scene's context and texture.</summary>
        /// <param name="cuda">The context.</param>
        /// <param name="texture">The texture.</param>
        public void Deconstruct(out LinuxCudaContext cuda, out LinuxOwnedTexture texture)
        {
            cuda = _opened.Context;
            texture = _texture;
        }

        public void Dispose()
        {
            _opened.Dispose();
            _texture.Dispose();
            _graphics.Dispose();
            _layer.Dispose();
        }
    }
}
