// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Recording;
using Denice.CrossPlatform.Windows.Recording;
using Denice.Desktop.Recording;
using FluentAssertions;
using SharpGen.Runtime;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows encoder's own parts against a sink writer, device and session with no encoder: the stream order and the
/// hardware-encoder requirement, the capture as a new NV12 conversion kept as the held frame, sample times in 100 ns units,
/// the eight-sample capacity as readiness, Media Foundation failures as <see cref="RecordingException"/>, finalization,
/// and one recording through the shared pipeline. The recording rules themselves are the pipeline's
/// (<see cref="RecordingPipelineTests"/>). Not hardware tests: they run on every Windows leg.
/// </summary>
public sealed class WindowsVideoEncoderTests : IDisposable
{
    private const string Destination = @"C:\recordings\out.mp4";
    private readonly PacingClock _clock = new();
    private readonly FakeGpuDevice _device = new();
    private readonly FakeMediaSession _session = new();
    private readonly FakeSinkWriter _writer = new();
    private readonly FakeGpuTexture _presentation = FakeGpuTexture.Create(64, 48, GpuFormat.Rgba8);

    public WindowsVideoEncoderTests()
    {
        _device.ProtectMultithreaded();
    }

    private FakeVideoProcessor Processor => _device.Processor;

    public void Dispose()
    {
        _presentation.Dispose();
        _writer.Dispose();
        _session.Dispose();
        _device.Dispose();
        _clock.Dispose();
    }

    [Fact]
    public void StartingAddsVideoThenAudioBeginsWritingAndRequiresTheHardwareEncoder()
    {
        using WindowsVideoEncoder encoder = Create();

        _writer.Path.Should().Be(Destination);
        _writer.Calls.Should().Equal("AddVideoStream", "AddAudioStream", "BeginWriting", "DescribeEncoder");
        _writer.VideoFormat.Should().Be(new FakeSinkWriter.VideoStreamFormat(64, 48, FrameClock.DefaultFramesPerSecond));
        _writer.AudioFormat.Should().Be(new FakeSinkWriter.AudioStreamFormat(48_000, 2));
        _writer.DescribedStream.Should().Be(FakeSinkWriter.VideoStream);
        encoder.Name.Should().Be("fake-hardware-encoder");
        encoder.IsReadyForVideo.Should().BeTrue();
        _writer.SampleSlots.CurrentCount.Should().Be(WindowsVideoEncoder.Capacity);
    }

    [Fact]
    public void ASoftwareEncoderFailsTheStartAndReleasesEverything()
    {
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
        _writer.Selection = new EncoderSelection(false, string.Empty);

        Action create = () => Create().Dispose();

        create.Should().Throw<PlatformNotSupportedException>().WithMessage("Media Foundation did not select the requested video encoder.");
    }

    [Fact]
    public void ADeviceWithoutMultithreadProtectionIsRefusedBeforeAnyWriterExists()
    {
        bool writerCreated = false;
        using var unprotected = new FakeGpuDevice();

        Action create = () => WindowsVideoEncoder.Create(Destination, unprotected, 64, 48, _clock, () => _presentation, () => _session, (_, _, _) =>
        {
            writerCreated = true;
            return _writer;
        }).Dispose();

        create.Should().Throw<InvalidOperationException>().WithMessage("Media Foundation requires the shared D3D11 device to be multithread protected.");
        writerCreated.Should().BeFalse();
        _session.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void AnAacTrackThatCannotBeCreatedFailsTheStartWithItsName()
    {
        _writer.AudioStreamFailure = new SharpGenException(Result.Fail);

        Action create = () => Create().Dispose();

        create.Should().Throw<RecordingException>().WithMessage("Recording could not start: Media Foundation could not create the AAC audio track (48 kHz stereo): *");
        _writer.Calls.Should().NotContain("BeginWriting");
        _writer.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void ACaptureConvertsThePresentationToANewTextureThatStaysTheHeldFrameAtItsOwnTimes()
    {
        using WindowsVideoEncoder encoder = Create();

        encoder.CaptureAndSubmit(0, 60);
        encoder.SubmitHeld(1, 60);
        encoder.SubmitHeld(2, 60);
        encoder.CaptureAndSubmit(3, 60);

        IGpuTexture first = Processor.Conversions[0].Destination;
        IGpuTexture second = Processor.Conversions[1].Destination;
        _writer.Video.Select(sample => sample.Texture).Should().Equal(first, first, first, second);
        _writer.Video.Select(sample => sample.Time).Should().Equal(0L, 166_666L, 333_333L, 500_000L);
        _writer.Video.Select(sample => sample.Duration).Should().Equal(166_666L, 166_667L, 166_667L, 166_666L);
        _writer.Video.Should().OnlyContain(sample => sample.Stream == FakeSinkWriter.VideoStream);
        first.Should().BeOfType<FakeGpuTexture>().Which.IsDisposed.Should().BeTrue("the held image is released once a newer one replaces it");
        second.Should().BeOfType<FakeGpuTexture>().Which.IsDisposed.Should().BeFalse();
        Processor.Conversions.Should().OnlyContain(conversion => ReferenceEquals(conversion.Source, _presentation));
    }

    [Fact]
    public void ReadinessIsAFreeSampleSlotAndAFullEncoderTakesNoFrameAndAllocatesNoTexture()
    {
        _writer.RetainsSamples = true;
        using WindowsVideoEncoder encoder = Create();
        encoder.CaptureAndSubmit(0, 60);
        for (int frame = 1; frame < WindowsVideoEncoder.Capacity; frame++)
        {
            encoder.SubmitHeld(frame, 60);
        }

        encoder.IsReadyForVideo.Should().BeFalse();
        Action capture = () => encoder.CaptureAndSubmit(WindowsVideoEncoder.Capacity, 60);

        capture.Should().Throw<RecordingException>().WithMessage("The hardware encoder retains all eight GPU video samples.");
        Processor.Conversions.Should().ContainSingle("capacity is reserved before a conversion texture is allocated");
        _writer.ReleaseRetained(1);
        encoder.IsReadyForVideo.Should().BeTrue();
        encoder.SubmitHeld(WindowsVideoEncoder.Capacity, 60);
        _writer.Video.Should().HaveCount(WindowsVideoEncoder.Capacity + 1);
    }

    [Fact]
    public void AFailedConversionIsARecordingFailureAndReturnsItsReservedSlot()
    {
        using WindowsVideoEncoder encoder = Create();
        Processor.ConvertFailure = new IOException("blt failed");

        Action capture = () => encoder.CaptureAndSubmit(0, 60);

        capture.Should().Throw<RecordingException>().WithMessage("blt failed").WithInnerException<IOException>();
        _writer.SampleSlots.CurrentCount.Should().Be(WindowsVideoEncoder.Capacity);
        _writer.Video.Should().BeEmpty();
    }

    [Fact]
    public void AudioTheSinkWriterRejectsIsARecordingFailureNamingMediaFoundation()
    {
        using WindowsVideoEncoder encoder = Create();
        _writer.AudioFailure = new SharpGenException(Result.Fail);

        Action write = () => encoder.Audio.Write(new float[960], 480, 0);

        write.Should().Throw<RecordingException>().WithMessage("Media Foundation rejected recorded audio: *");
    }

    [Fact]
    public void AHeldFrameNeedsACapturedFrame()
    {
        using WindowsVideoEncoder encoder = Create();

        Action held = () => encoder.SubmitHeld(0, 60);

        held.Should().Throw<RecordingException>().WithMessage("No captured frame is held.");
        _writer.SampleSlots.CurrentCount.Should().Be(WindowsVideoEncoder.Capacity);
    }

    [Fact]
    public void FinishingEndsBothSegmentsAndFinalizesAndDisposingReleasesEverythingButTheBorrowedDevice()
    {
        WindowsVideoEncoder encoder = Create();
        encoder.CaptureAndSubmit(0, 60);

        encoder.EndVideo();
        encoder.Audio.End();
        encoder.FinishWriting().Should().BeTrue();
        encoder.ThrowIfFailed();
        encoder.Dispose();
        encoder.Dispose();

        _writer.EndedSegments.Should().Equal(FakeSinkWriter.VideoStream, FakeSinkWriter.AudioStream);
        _writer.Finalized.Should().BeTrue();
        _writer.IsDisposed.Should().BeTrue();
        Processor.IsDisposed.Should().BeTrue();
        _session.IsDisposed.Should().BeTrue();
        _device.IsDisposed.Should().BeFalse("the compositor's device is borrowed");
    }

    [Fact]
    public void ACancelledRecordingIsNotFinalized()
    {
        WindowsVideoEncoder encoder = Create();

        encoder.Cancel();
        encoder.Dispose();

        _writer.Finalized.Should().BeFalse();
        _writer.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void OneRecordingThroughThePipelineHoldsTheImageThroughMissedSlotsAndFinalizes()
    {
        RecordingPipeline pipeline = RecordingPipeline.Create();
        _ = pipeline.Start(_clock, () => Create(), _ => { });

        pipeline.RecordFrame(0);
        pipeline.RecordFrame(3);
        pipeline.StopIntake();
        pipeline.Finish();

        _writer.Video.Select(sample => sample.Time).Should().Equal(0L, 166_666L, 333_333L, 500_000L);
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
        short[] samples = new short[1024];

        WindowsVideoEncoder.WriteAudioSamples(_writer, FakeSinkWriter.AudioStream, samples, 480, 48_000);

        _writer.Audio.Should().Equal(new FakeSinkWriter.AudioSample(FakeSinkWriter.AudioStream, 960, 10_000_000, 100_000));
        _writer.AudioFailure = new SharpGenException(Result.Fail);
        Action rejected = () => WindowsVideoEncoder.WriteAudioSamples(_writer, FakeSinkWriter.AudioStream, samples, 480, 0);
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

    private WindowsVideoEncoder Create() =>
        WindowsVideoEncoder.Create(Destination, _device, 64, 48, _clock, () => _presentation, () => _session, (path, device, capacity) =>
        {
            device.Should().BeSameAs(_device);
            return _writer.Open(path, capacity);
        });
}
