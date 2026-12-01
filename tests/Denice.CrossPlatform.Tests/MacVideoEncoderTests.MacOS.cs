// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.CrossPlatform.MacOS.Recording;
using Denice.Desktop.Recording;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The macOS encoder's own parts against a writer with no encoder: the writer and AAC input it starts, the frame capture
/// into a pool buffer kept as the held frame, the pool's backpressure and failures as readiness, the writer's errors as
/// <see cref="RecordingException"/>, finalization and cancel, and one recording through the shared pipeline. The
/// recording rules themselves are the pipeline's (<see cref="RecordingPipelineTests"/>). Not hardware tests: they run on
/// every Mac leg.
/// </summary>
public sealed class MacVideoEncoderTests : IDisposable
{
    private const string Destination = "/recordings/out.mp4";
    private const string WriterError = "fake encoder error (FakeDomain 7). details";
    private readonly PacingClock _clock = new();
    private readonly FakeVideoWriter _writer = new();
    private readonly FakeAudioInput _audio = new();
    private readonly List<IPixelBuffer> _captures = [];

    public void Dispose()
    {
        _audio.Dispose();
        _writer.Dispose();
        _writer.Release();
        _clock.Dispose();
    }

    [Fact]
    public void TheWriterIsCreatedForTheDestinationAndStartedAtSixtyFramesWithTheAudioInput()
    {
        (string Path, int Width, int Height)? created = null;

        using MacVideoEncoder encoder = MacVideoEncoder.Create(
            Destination,
            64,
            48,
            Capture,
            (path, width, height) =>
            {
                created = (path, width, height);
                return _writer;
            },
            writer =>
            {
                writer.Should().BeSameAs(_writer);
                return _audio;
            });

        created.Should().Be((Destination, 64, 48));
        _writer.StartedFps.Should().Be(FrameClock.DefaultFramesPerSecond);
        encoder.Name.Should().Be("AVFoundation H.264");
        encoder.Audio.Should().BeSameAs(_audio);
    }

    [Fact]
    public void AWriterThatCannotStartFailsWithItsErrorAndReleasesEverything()
    {
        _writer.StartResult = false;

        Action create = () => Create().Dispose();

        create.Should().Throw<RecordingException>().WithMessage("Cannot start MP4 recording: " + WriterError);
        _writer.Disposed.IsSet.Should().BeTrue();
        _audio.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void AnAudioInputTheWriterRejectsFailsCreation()
    {
        Action create = () => MacVideoEncoder.Create(Destination, 64, 64, Capture, (_, _, _) => _writer, _ => throw new IOException("The MP4 writer cannot accept AAC audio.")).Dispose();

        create.Should().Throw<IOException>().WithMessage("*cannot accept AAC audio*");
        _writer.Disposed.IsSet.Should().BeTrue();
    }

    [Fact]
    public void ACaptureCopiesThePresentedFrameIntoAPoolBufferThatStaysTheHeldFrame()
    {
        MacVideoEncoder encoder = Create();
        encoder.IsReadyForVideo.Should().BeTrue();

        encoder.CaptureAndSubmit(0, 60);
        encoder.SubmitHeld(1, 60);
        encoder.SubmitHeld(2, 60);

        _writer.Appended.Should().Equal(0, 1, 2);
        _captures.Should().ContainSingle().Which.Surface.Should().Be(_writer.Buffers[0].Surface);
        _writer.Buffers.Should().ContainSingle().Which.Copies.Should().Be(1);
        _writer.LiveReferences.Should().Be(1, "the encoder keeps the held frame");

        encoder.CaptureAndSubmit(3, 60);

        _writer.Buffers.Should().HaveCount(2);
        _writer.Buffers[0].References.Should().Be(0, "a newer capture replaces the held frame");
        _writer.LiveReferences.Should().Be(1);
        encoder.Dispose();
        _writer.LiveReferences.Should().Be(0);
    }

    [Fact]
    public void APoolAtItsAllocationThresholdIsBackpressureAndTheNextReadyBufferIsReservedForTheFrame()
    {
        using MacVideoEncoder encoder = Create();
        _writer.QueuePoolStatuses(MacVideoEncoder.AllocationThresholdExceeded);

        encoder.IsReadyForVideo.Should().BeFalse();
        encoder.ThrowIfFailed();
        encoder.IsReadyForVideo.Should().BeTrue();
        encoder.IsReadyForVideo.Should().BeTrue();

        _writer.Buffers.Should().ContainSingle("the reserved buffer is kept for the next frame");
        encoder.CaptureAndSubmit(0, 60);
        _writer.Buffers.Should().ContainSingle();
        _writer.Appended.Should().Equal(0);
    }

    [Fact]
    public void AnyOtherPoolStatusIsAFailure()
    {
        using MacVideoEncoder encoder = Create();
        _writer.QueuePoolStatuses(-6660);

        encoder.IsReadyForVideo.Should().BeFalse();
        Action check = encoder.ThrowIfFailed;

        check.Should().Throw<RecordingException>().WithMessage("Cannot allocate recording pixel buffer: -6660.");
    }

    [Fact]
    public void ReadinessFollowsTheVideoInputAndAStoppedWriterIsAFailure()
    {
        using MacVideoEncoder encoder = Create();
        _writer.ReadyForVideo = () => false;

        encoder.IsReadyForVideo.Should().BeFalse();
        _writer.Buffers.Should().BeEmpty("no buffer is reserved while the input is not ready");
        encoder.ThrowIfFailed();
        _writer.Writing = false;

        encoder.IsReadyForVideo.Should().BeFalse();
        Action check = encoder.ThrowIfFailed;
        check.Should().Throw<RecordingException>().WithMessage("Recording encoder stopped: " + WriterError);
    }

    [Fact]
    public void AnAppendTheWriterRefusesFailsWithItsErrorAndReleasesTheBuffer()
    {
        using MacVideoEncoder encoder = Create();
        _writer.AppendResult = false;

        Action capture = () => encoder.CaptureAndSubmit(0, 60);

        capture.Should().Throw<RecordingException>().WithMessage("Cannot append recording frame: " + WriterError);
        _writer.LiveReferences.Should().Be(0);
    }

    [Fact]
    public void ACopyFailureIsARecordingFailureAndReleasesTheBuffer()
    {
        using MacVideoEncoder encoder = MacVideoEncoder.Create(Destination, 64, 64, _ => throw new IOException("Cannot read the composed GPU frame for recording."), (_, _, _) => _writer, _ => _audio);

        Action capture = () => encoder.CaptureAndSubmit(0, 60);

        capture.Should().Throw<RecordingException>().WithMessage("Cannot read the composed GPU frame for recording.").WithInnerException<IOException>();
        _writer.LiveReferences.Should().Be(0);
        _writer.Appended.Should().BeEmpty();
    }

    [Fact]
    public void AHeldFrameNeedsACapturedFrame()
    {
        using MacVideoEncoder encoder = Create();

        Action held = () => encoder.SubmitHeld(0, 60);

        held.Should().Throw<RecordingException>().WithMessage("No captured frame is held.");
    }

    [Fact]
    public void FinishingEndsTheVideoAndFinalizesAndARefusedFinalizationNamesTheFragments()
    {
        using MacVideoEncoder encoder = Create();

        encoder.EndVideo();
        encoder.FinishWriting().Should().BeTrue();
        _writer.FinishResult = false;
        Action finish = () => encoder.FinishWriting();

        _writer.VideoFinished.Should().BeTrue();
        finish.Should().Throw<RecordingException>().WithMessage($"Cannot finalize recording; recoverable fragments remain at {Destination}: {WriterError}");
    }

    [Fact]
    public void CancellingCancelsWritingAndDisposingReleasesEverythingOnce()
    {
        MacVideoEncoder encoder = Create();

        encoder.Cancel();
        encoder.Dispose();
        encoder.Dispose();

        _writer.Cancelled.Should().BeTrue();
        _writer.VideoFinished.Should().BeFalse();
        _writer.Disposed.IsSet.Should().BeTrue();
        _audio.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void OneRecordingThroughThePipelineCapturesHoldsFinalizesAndReleasesEveryBuffer()
    {
        RecordingPipeline pipeline = RecordingPipeline.Create();
        _ = pipeline.Start(_clock, () => Create(), _ => { });

        pipeline.RecordFrame(0);
        pipeline.RecordFrame(3);
        pipeline.StopIntake();
        pipeline.Finish();

        _writer.Appended.Should().Equal(0, 1, 2, 3);
        _writer.Buffers.Sum(buffer => buffer.Copies).Should().Be(2, "each captured frame is copied once; held frames reuse the previous copy");
        _writer.VideoFinished.Should().BeTrue();
        _writer.Disposed.IsSet.Should().BeTrue();
        _writer.LiveReferences.Should().Be(0, "finishing releases the encoder and its held frame");
        _audio.Ended.Should().BeTrue();
        _audio.Writes.Should().OnlyContain(write => write.Silent);
        pipeline.RecordingError.Should().BeNull();
        pipeline.EncodedFrames.Should().Be(4);
    }

    private void Capture(IPixelBuffer buffer)
    {
        _captures.Add(buffer);
        buffer.CopyFrom(1, 64 * 4);
    }

    private MacVideoEncoder Create() => MacVideoEncoder.Create(Destination, 64, 64, Capture, (_, _, _) => _writer, _ => _audio);
}
