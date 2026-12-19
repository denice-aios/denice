// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;
using Denice.CrossPlatform.Windows.Recording;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using Denice.TestHelpers;
using FluentAssertions;
using SharpGen.Runtime;
using SkiaSharp;
using Xilium.CefGlue;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows encoder's own parts against a sink writer, device and session with no encoder: the stream order and the
/// hardware-encoder requirement, the capture as an NV12 conversion into a free slot of a pool of eight textures, submitted
/// without waiting and finished once the window's frame signal passes it, each frame written once at its own slot's time
/// with no copy for the slots it skips, a slot freed when Media Foundation releases its sample (no frame is kept after it
/// is written), the pool kept across recordings of one size, sample times in 100 ns units, a free slot and the eight-sample
/// capacity (pending captures included) as readiness, Media Foundation failures as <see cref="RecordingException"/>,
/// finalization,
/// and one recording through the shared pipeline. The recording rules themselves are the pipeline's
/// (<see cref="RecordingPipelineTests"/>). Not hardware tests: they run on every Windows leg. The encoder records the
/// registered desktop window's composition: each test opens a real Win32 window (no graphics adapter is needed) whose GPU,
/// ANGLE and Skia are fakes, composes one 64x48 presentation texture, and registers the encoder, sink writer, session and
/// clock on its own layer (<see cref="Begin"/>).
/// </summary>
public sealed class WindowsVideoEncoderTests : IDisposable
{
    private const string Destination = @"C:\recordings\out.mp4";
    private readonly PacingClock _clock = new();
    private readonly FakeGraphicsAdapters _gpu = new(new DisplayAdapter("Fake GPU", 0x10DE, 0x2204, false, 0x1_0000_A001));
    private readonly FakeAngle _angle = new();
    private readonly FakeSkiaGpu _skia = new();
    private readonly FakeMediaSession _session = new();
    private readonly FakeSinkWriter _writer;
    private readonly WindowsDesktopWindow _window = new();
    private readonly WindowsVideoEncoder _encoder = new();

    public WindowsVideoEncoderTests()
    {
        _writer = new FakeSinkWriter(_gpu);
    }

    /// <summary>Gets the compositor's device, which the encoder borrows.</summary>
    private FakeGpuDevice Device => _gpu.Created[0];

    /// <summary>Gets the composed presentation texture the encoder captures.</summary>
    private FakeGpuTexture Presentation => Device.Created[0];

    private FakeVideoProcessor Processor => Device.Processor;

    /// <summary>Gets the NV12 textures made on the compositor's device, in the order they were made.</summary>
    private List<FakeGpuTexture> Nv12Textures => [.. Device.Created.Where(texture => texture.Layout.Format == GpuFormat.Nv12)];

    /// <summary>Gets the NV12 slot of each video sample written, in order.</summary>
    private IEnumerable<int> WrittenSlots => _writer.Video.Select(sample => sample.Slot);

    public void Dispose()
    {
        // Each test's run has closed the encoder and the window already; closing again does nothing.
        _encoder.Dispose();
        _window.Dispose();
        _session.Dispose();
        _clock.Dispose();
    }

    [Fact]
    public void StartingAddsVideoThenAudioBeginsWritingAndRequiresTheHardwareEncoder()
    {
        using Run run = Begin();
        IVideoEncoder encoder = Create();

        _writer.Path.Should().Be(Destination);
        _writer.Calls.Should().Equal("AddVideoStream", "AddAudioStream", "BeginWriting", "DescribeEncoder");
        _writer.VideoFormat.Should().Be(new FakeSinkWriter.VideoStreamFormat(64, 48, FrameClock.DefaultFramesPerSecond));
        _writer.AudioFormat.Should().Be(new FakeSinkWriter.AudioStreamFormat(48_000, 2));
        _writer.DescribedStream.Should().Be(FakeSinkWriter.VideoStream);
        encoder.Name.Should().Be("fake-hardware-encoder");
        encoder.IsReadyForVideo.Should().BeTrue();
        _writer.Slots.Capacity.Should().Be(WindowsVideoEncoder.Capacity);
        _writer.Slots.Total.Should().Be(0);
        Nv12Textures.Should().HaveCount(WindowsVideoEncoder.Capacity, "the pool is made at the recording size when it starts");
        Nv12Textures.Should().OnlyContain(texture => texture.Layout == new GpuTextureLayout(64, 48, GpuFormat.Nv12, 1, 1, 1));
    }

    [Fact]
    public void ASoftwareEncoderFailsTheStartAndReleasesEverything()
    {
        using Run run = Begin();
        _writer.Selection = new EncoderSelection(true, string.Empty);

        Action create = () => Create().Dispose();

        create.Should().Throw<PlatformNotSupportedException>().WithMessage("Media Foundation selected a software H.264 encoder.");
        _writer.IsDisposed.Should().BeTrue();
        Processor.IsDisposed.Should().BeTrue();
        _session.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void ATransformThatIsNoVideoEncoderFailsTheStart()
    {
        using Run run = Begin();
        _writer.Selection = new EncoderSelection(false, string.Empty);

        Action create = () => Create().Dispose();

        create.Should().Throw<PlatformNotSupportedException>().WithMessage("Media Foundation did not select the requested video encoder.");
    }

    [Fact]
    public void ADeviceWithoutMultithreadProtectionIsRefusedBeforeAnyWriterExists()
    {
        using Run run = Begin();
        using TestLayer unprotected = TestLookup.Begin(Unfaked.Production).Wrap<IGpuDevice>(device => new UnprotectedDevice(device));

        Action create = () => Create().Dispose();

        create.Should().Throw<InvalidOperationException>().WithMessage("Media Foundation requires the shared D3D11 device to be multithread protected.");
        _writer.Path.Should().BeNull("no writer is created");
        _session.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void AnAacTrackThatCannotBeCreatedFailsTheStartWithItsName()
    {
        using Run run = Begin();
        _writer.AudioStreamFailure = new SharpGenException(Result.Fail);

        Action create = () => Create().Dispose();

        create.Should().Throw<RecordingException>().WithMessage("Recording could not start: Media Foundation could not create the AAC audio track (48 kHz stereo): *");
        _writer.Calls.Should().NotContain("BeginWriting");
        _writer.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void ACaptureConvertsThePresentationIntoAPooledTextureWrittenOnceAtItsOwnSlot()
    {
        using Run run = Begin();
        IVideoEncoder encoder = Create();

        CaptureAndSubmit(encoder, 0);
        CaptureAndSubmit(encoder, 3);

        Processor.Conversions.Should().HaveCount(2, "skipped slots are not copied");
        _writer.Video.Select(sample => sample.Texture).Should().Equal(Nv12Textures[0], Nv12Textures[0]);
        WrittenSlots.Should().Equal([0, 0], "frame 0's slot is free once Media Foundation releases it; nothing keeps it");
        _writer.Video.Select(sample => sample.Time).Should().Equal([0L, 500_000L], "slots 1 and 2 get no copy: frame 0 stays on screen until frame 3");
        _writer.Video.Select(sample => sample.Duration).Should().Equal(166_666L, 166_666L);
        _writer.Video.Should().OnlyContain(sample => sample.Stream == FakeSinkWriter.VideoStream);
        Nv12Textures.Should().HaveCount(WindowsVideoEncoder.Capacity, "no capture makes a texture");
        Nv12Textures.Should().OnlyContain(texture => !texture.IsDisposed);
        Processor.Conversions.Should().OnlyContain(conversion => ReferenceEquals(conversion.Source, Presentation));
    }

    [Fact]
    public void ASlotsTextureIsReusedOnceMediaFoundationReleasesItsSample()
    {
        using Run run = Begin();
        IVideoEncoder encoder = Create();

        CaptureAndSubmit(encoder, 0);
        CaptureAndSubmit(encoder, 1);
        CaptureAndSubmit(encoder, 2);

        WrittenSlots.Should().Equal(0, 0, 0);
        Processor.Conversions.Select(conversion => conversion.Destination).Should().Equal(Nv12Textures[0], Nv12Textures[0], Nv12Textures[0]);
        Nv12Textures.Should().HaveCount(WindowsVideoEncoder.Capacity);
    }

    [Fact]
    public void ASlotStaysBusyUntilMediaFoundationReleasesItsSample()
    {
        _writer.RetainsSamples = true;
        using Run run = Begin();
        IVideoEncoder encoder = Create();
        CaptureAndSubmit(encoder, 0);
        CaptureAndSubmit(encoder, 1);

        encoder.Capture(2);
        _writer.ReleaseRetained(1);
        encoder.Capture(3);

        Processor.Conversions.Select(conversion => conversion.Destination).Should().Equal(Nv12Textures[0], Nv12Textures[1], Nv12Textures[2], Nv12Textures[0]);
        _writer.Slots.Held(0).Should().Be(0);
        _writer.Slots.Held(1).Should().Be(1);
    }

    [Fact]
    public void AWrittenFrameKeepsNoSlotSoEightCapturesCanFollowIt()
    {
        using Run run = Begin();
        IVideoEncoder encoder = Create();
        CaptureAndSubmit(encoder, 0);
        for (int frame = 1; frame <= WindowsVideoEncoder.Capacity; frame++)
        {
            encoder.Capture(frame);
        }

        Processor.Conversions.Select(conversion => conversion.Destination).Skip(1).Should().Equal(Nv12Textures, "frame 0's slot is not kept once it is written");
        encoder.IsReadyForVideo.Should().BeFalse("eight captures are pending");
        Action capture = () => encoder.Capture(WindowsVideoEncoder.Capacity + 1);

        capture.Should().Throw<RecordingException>().WithMessage("The hardware encoder retains all eight GPU video samples.");
        Processor.Conversions.Should().HaveCount(WindowsVideoEncoder.Capacity + 1);
        WrittenSlots.Should().Equal(0);
    }

    [Fact]
    public void EightSamplesHeldByMediaFoundationMakeTheEncoderBusyUntilOneIsReleased()
    {
        _writer.RetainsSamples = true;
        using Run run = Begin();
        IVideoEncoder encoder = Create();
        for (int frame = 0; frame < WindowsVideoEncoder.Capacity; frame++)
        {
            CaptureAndSubmit(encoder, frame);
        }

        encoder.IsReadyForVideo.Should().BeFalse();
        Action capture = () => encoder.Capture(WindowsVideoEncoder.Capacity);

        capture.Should().Throw<RecordingException>().WithMessage("The hardware encoder retains all eight GPU video samples.");
        Processor.Conversions.Should().HaveCount(WindowsVideoEncoder.Capacity, "capacity is checked before a conversion");
        WrittenSlots.Should().Equal(Enumerable.Range(0, WindowsVideoEncoder.Capacity));
        _writer.ReleaseRetained(1);
        encoder.IsReadyForVideo.Should().BeTrue();
        CaptureAndSubmit(encoder, WindowsVideoEncoder.Capacity);
        _writer.Video.Should().HaveCount(WindowsVideoEncoder.Capacity + 1);
        _writer.Video[^1].Slot.Should().Be(0, "slot 0's sample was the one Media Foundation released");
    }

    [Fact]
    public void ACaptureIsSubmittedWithoutWaitingAndFinishesWhenTheWindowsFrameSignalPassesIt()
    {
        using Run run = Begin();
        IVideoEncoder encoder = Create();

        encoder.Capture(4);

        Processor.Conversions.Should().ContainSingle();
        Device.CreatedFences.Should().BeEmpty("the conversion is not waited for");
        _writer.Video.Should().BeEmpty("a capture reaches the encoder only when it is submitted");
        encoder.IsCaptured(4).Should().BeFalse();
        _window.SignalFrame(3);
        encoder.IsCaptured(4).Should().BeFalse("the window's signal has reached frame 3 only");
        _window.SignalFrame(4);
        encoder.IsCaptured(4).Should().BeTrue();
        encoder.Submit(4, 60);
        _writer.Video.Single().Texture.Should().BeSameAs(Processor.Conversions[0].Destination);
    }

    [Fact]
    public void PendingCapturesHoldTheirSampleSlots()
    {
        using Run run = Begin();
        IVideoEncoder encoder = Create();

        for (int frame = 0; frame < WindowsVideoEncoder.Capacity; frame++)
        {
            encoder.Capture(frame);
        }

        encoder.IsReadyForVideo.Should().BeFalse("eight captures are still pending");
        Processor.Conversions.Select(conversion => conversion.Destination).Should().Equal(Nv12Textures);
    }

    [Fact]
    public void OnlyTheOldestCaptureIsSubmitted()
    {
        using Run run = Begin();
        IVideoEncoder encoder = Create();
        encoder.Capture(0);
        encoder.Capture(1);
        _window.SignalFrame(1);

        Action submit = () => encoder.Submit(1, 60);

        submit.Should().Throw<RecordingException>().WithMessage("The frame handed to the encoder is not its oldest capture.");
        _writer.Video.Should().BeEmpty();
    }

    [Fact]
    public void ClosingForgetsThePendingCapturesAndARestartAtTheSameSizeReusesThePool()
    {
        using Run run = Begin();
        IVideoEncoder encoder = Create();
        encoder.Capture(0);
        encoder.Capture(1);

        encoder.Close();
        Nv12Textures.Should().OnlyContain(texture => !texture.IsDisposed, "the pool stays for the next recording");
        _ = Create();
        CaptureAndSubmit(encoder, 0);

        Nv12Textures.Should().HaveCount(WindowsVideoEncoder.Capacity, "a restart at the same size makes no texture");
        WrittenSlots.Should().Equal(0);
    }

    [Fact]
    public void ARestartAtAnotherSizeMakesThePoolAgainAndDisposingReleasesIt()
    {
        using Run run = Begin();
        IVideoEncoder encoder = Create();
        List<FakeGpuTexture> first = Nv12Textures;

        encoder.Close();
        encoder.Start(Destination, new SKSizeI(32, 24), FrameClock.DefaultFramesPerSecond);

        first.Should().OnlyContain(texture => texture.IsDisposed);
        List<FakeGpuTexture> second = [.. Nv12Textures.Except(first)];
        second.Should().HaveCount(WindowsVideoEncoder.Capacity);
        second.Should().OnlyContain(texture => texture.Layout == new GpuTextureLayout(32, 24, GpuFormat.Nv12, 1, 1, 1) && !texture.IsDisposed);
        encoder.Dispose();
        second.Should().OnlyContain(texture => texture.IsDisposed);
    }

    [Fact]
    public void AFailedConversionIsARecordingFailureAndLeavesItsSlotFree()
    {
        using Run run = Begin();
        IVideoEncoder encoder = Create();
        Processor.ConvertFailure = new IOException("blt failed");

        Action capture = () => encoder.Capture(0);

        capture.Should().Throw<RecordingException>().WithMessage("blt failed").WithInnerException<IOException>();
        _writer.Video.Should().BeEmpty();
        Processor.ConvertFailure = null;
        CaptureAndSubmit(encoder, 0);
        WrittenSlots.Should().Equal(0);
    }

    [Fact]
    public void AudioTheSinkWriterRejectsIsARecordingFailureNamingMediaFoundation()
    {
        using Run run = Begin();
        IVideoEncoder encoder = Create();
        _writer.AudioFailure = new SharpGenException(Result.Fail);

        Action write = () => encoder.Audio.Write(new float[960], 480, 0);

        write.Should().Throw<RecordingException>().WithMessage("Media Foundation rejected recorded audio: *");
    }

    [Fact]
    public void FinishingEndsBothSegmentsAndFinalizesAndDisposingReleasesEverythingButTheBorrowedDevice()
    {
        using Run run = Begin();
        IVideoEncoder encoder = Create();
        CaptureAndSubmit(encoder, 0);

        encoder.EndVideo();
        encoder.Audio.Complete();
        encoder.FinishWriting().Should().BeTrue();
        encoder.ThrowIfFailed();
        encoder.Dispose();
        encoder.Dispose();

        _writer.EndedSegments.Should().Equal(FakeSinkWriter.VideoStream, FakeSinkWriter.AudioStream);
        _writer.Finalized.Should().BeTrue();
        _writer.IsDisposed.Should().BeTrue();
        Processor.IsDisposed.Should().BeTrue();
        _session.IsDisposed.Should().BeTrue();
        Nv12Textures.Should().OnlyContain(texture => texture.IsDisposed);
        Device.IsDisposed.Should().BeFalse("the compositor's device is borrowed");
    }

    [Fact]
    public void AFailureTheNativeReleaseKeeperRecordedIsARecordingFailureRaisedOnce()
    {
        using Run run = Begin();
        IVideoEncoder encoder = Create();
        encoder.ThrowIfFailed();
        ServiceLookup.Get<INativeReleaseFailures>().StillHeldAtShutdown("SampleRelease");

        Action check = encoder.ThrowIfFailed;

        check.Should().Throw<RecordingException>().WithMessage("The native NativeRelease callback failed: *")
            .WithInnerException<CallbackFailedException>().WithInnerException<InvalidOperationException>()
            .WithMessage("Native code still held the SampleRelease callback when the native release keeper shut down.");
        check.Should().NotThrow("the failure was raised once");
    }

    [Fact]
    public void ACancelledRecordingIsNotFinalized()
    {
        using Run run = Begin();
        IVideoEncoder encoder = Create();

        encoder.Cancel();
        encoder.Dispose();

        _writer.Finalized.Should().BeFalse();
        _writer.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void OneRecordingThroughThePipelineWritesEachFrameAtItsSlotAndFinalizes()
    {
        using Run run = Begin();
        RecordingPipeline pipeline = RecordingPipeline.Create();
        _ = pipeline.Start(Create, _ => { });

        // The frames thread signals each frame after its recording copy, as the core does.
        pipeline.RecordFrame(0);
        _window.SignalFrame(0);
        pipeline.RecordFrame(3);
        _window.SignalFrame(3);
        pipeline.StopIntake();
        pipeline.Finish();

        _writer.Video.Select(sample => sample.Time).Should().Equal([0L, 500_000L], "frame 0 stays on screen until frame 3");
        Processor.Conversions.Should().HaveCount(2);
        _writer.EndedSegments.Should().BeEquivalentTo(new[] { FakeSinkWriter.AudioStream, FakeSinkWriter.VideoStream });
        _writer.Finalized.Should().BeTrue();
        _writer.Audio.Should().NotBeEmpty("the video's time is recorded as known silence while no browser stream plays");
        _writer.IsDisposed.Should().BeTrue();
        _session.IsDisposed.Should().BeTrue();
        pipeline.RecordingError.Should().BeNull();
        pipeline.EncoderName.Should().Be("fake-hardware-encoder");
    }

    [Fact]
    public void AudioIsWrittenAtItsTimelinePositionAndARejectionNamesMediaFoundation()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Fail).Use<ISinkWriter>(_writer);
        Handle writer = _writer.CreateForAudio(Destination);
        short[] samples = new short[1024];

        WindowsVideoEncoder.WriteAudioSamples(writer, FakeSinkWriter.AudioStream, samples, 480, 48_000);

        _writer.Audio.Should().Equal(new FakeSinkWriter.AudioSample(FakeSinkWriter.AudioStream, 960, 10_000_000, 100_000));
        _writer.AudioFailure = new SharpGenException(Result.Fail);
        Action rejected = () => WindowsVideoEncoder.WriteAudioSamples(writer, FakeSinkWriter.AudioStream, samples, 480, 0);
        rejected.Should().Throw<RecordingException>().WithMessage("Media Foundation rejected recorded audio: *");
    }

    [Theory]
    [InlineData(0L, 60, 0L)]
    [InlineData(1L, 60, 166_666L)]
    [InlineData(59L, 60, 9_833_333L)]
    [InlineData(60L, 60, 10_000_000L)]
    [InlineData(48_000L, 48_000, 10_000_000L)]
    [InlineData(1L, 48_000, 208L)]
    public void ATimelinePositionIsItsMediaTimeInWhole100NanosecondUnits(long position, int rate, long expected) =>
        WindowsVideoEncoder.SampleTime(position, rate).Should().Be(expected);

    /// <summary>Captures a frame, signals it on the window as the frames thread does after the copy, and submits it.</summary>
    private void CaptureAndSubmit(IVideoEncoder encoder, long frame)
    {
        encoder.Capture(frame);
        _window.SignalFrame(frame);
        encoder.IsCaptured(frame).Should().BeTrue();
        encoder.Submit(frame, 60);
    }

    /// <summary>Starts the registered encoder on the compositor's 64x48 composition, as the desktop does.</summary>
    /// <returns>The started encoder.</returns>
    private IVideoEncoder Create()
    {
        IVideoEncoder encoder = ServiceLookup.Get<IVideoEncoder>();
        try
        {
            encoder.Start(Destination, new SKSizeI(64, 48), FrameClock.DefaultFramesPerSecond);
        }
        finally
        {
            if (_writer.Device is not null)
            {
                _writer.Device.Should().BeSameAs(Device.State, "the writer encodes on the compositor's device");
            }
        }

        return encoder;
    }

    /// <summary>
    /// Begins the test's layer: the fake GPU, ANGLE and Skia under a real Win32 window, the encoder, sink writer, session and
    /// clock; then opens the window and composes the presentation texture the encoder captures.
    /// </summary>
    /// <returns>The run, which closes the encoder and the window before it ends the layer.</returns>
    private Run Begin()
    {
        TestLayer layer = _gpu.Use(TestLookup.Begin(Unfaked.Production))
            .Use<IAngle>(_angle)
            .Use<ISkiaGpu>(_skia)
            .Use<TimeProvider>(_clock)
            .Use<MediaSessionMaker>(() => _session)
            .Use<ISinkWriter>(_writer)
            .Use(_window)
            .Use<IDesktopWindow>(_window)
            .Use<IWindowFrames>(_window)
            .Use<IVideoEncoder>(_encoder);
        var run = new Run(layer, _window, _encoder);
        try
        {
            _window.Open(64, 48, new CallbackFailures());
            _window.Gpu.CreatePresentationTarget(64, 48).Dispose();
            return run;
        }
        catch
        {
            run.Dispose();
            throw;
        }
    }

    /// <summary>
    /// One test's layer with its window and encoder, which is disposed (its NV12 pool released) while the layer still
    /// answers their services.
    /// </summary>
    /// <param name="layer">The test's layer.</param>
    /// <param name="window">The desktop window.</param>
    /// <param name="encoder">The encoder.</param>
    private sealed class Run(TestLayer layer, WindowsDesktopWindow window, WindowsVideoEncoder encoder) : IDisposable
    {
        public void Dispose()
        {
            encoder.Dispose();
            window.Close();
            layer.Dispose();
        }
    }

    /// <summary>The compositor's device, reporting that its immediate context is not multithread protected.</summary>
    /// <param name="real">The fake GPU's device service.</param>
    private sealed class UnprotectedDevice(IGpuDevice real) : IGpuDevice
    {
        public Handle NativePointer(Handle device) => real.NativePointer(device);

        public bool IsMultithreadProtected(Handle device) => false;

        public DisplayAdapter Adapter(Handle device) => real.Adapter(device);

        public int RemovedReason(Handle device) => real.RemovedReason(device);

        public void ProtectMultithreaded(Handle device) => real.ProtectMultithreaded(device);

        public Handle CreateTexture(Handle device, uint width, uint height, GpuFormat format, GpuTextureUse use) =>
            real.CreateTexture(device, width, height, format, use);

        public Handle CreateTexture(Handle device, uint width, uint height, GpuFormat format, GpuTextureUse use, nint pixels, uint rowPitch) =>
            real.CreateTexture(device, width, height, format, use, pixels, rowPitch);

        public Handle BorrowFrame(CefAcceleratedPaintInfo info) => real.BorrowFrame(info);

        public Handle OpenSharedTexture(Handle device, Handle handle) => real.OpenSharedTexture(device, handle);

        public void Copy(Handle device, Handle destination, Handle source) => real.Copy(device, destination, source);

        public Handle CreateFence(Handle device) => real.CreateFence(device);

        public Handle CreateSharedFence(Handle device) => real.CreateSharedFence(device);

        public Handle OpenSharedFence(Handle device, Handle handle) => real.OpenSharedFence(device, handle);

        public Handle CreateVideoProcessor(Handle device) => real.CreateVideoProcessor(device);

        public void Release(Handle device) => real.Release(device);
    }
}
