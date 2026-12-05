// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Desktop.Recording;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The one recording pipeline every desktop drives, against an encoder with no hardware, on every OS: the timeline's
/// origin after the encoder's start, increasing frame times, backpressure drops that keep their time gap, held-frame
/// fill (at most eight per submission) and the traced drain that fails once the encoder takes no held frame for five
/// seconds, the audio track's silence and end, finalization
/// on a worker under one thirty-second timeout with the encoder released only after the worker returns, the empty
/// recording's cancel and single failure, start failures and recording errors (shown once in the window title), the
/// browser audio forwarding, and the recording's thread.
/// </summary>
public sealed class RecordingPipelineTests : IDisposable
{
    private const string Packet = "Audio packet: channels=1, frames=480, rate=48000, pts=10, position=0. Audio samples=";
    private static readonly float[] Packet480 = new float[480 * 2];
    private readonly PacingClock _clock = new();
    private readonly FakeVideoEncoder _encoder = new();
    private readonly RecordingPipeline _pipeline = RecordingPipeline.Create();
    private readonly List<string> _titles = [];

    public void Dispose()
    {
        _encoder.Dispose();
        _encoder.Release();
        _clock.Dispose();
    }

    [Fact]
    public void TheTimelineStartsOnceTheEncoderHasStartedAndTheRecordingIsAttached()
    {
        using TestLayer layer = Begin();
        FrameClock frames = _pipeline.Start(
            () =>
            {
                _clock.Advance(TimeSpan.FromSeconds(2));
                return _encoder;
            },
            _titles.Add);

        frames.OriginTimestamp.Should().Be(_clock.GetTimestamp(), "frame 0 is the encoder's first frame and audio sample");
        frames.FramesPerSecond.Should().Be(60);
        _pipeline.IsRecording.Should().BeTrue();
        _pipeline.EncoderName.Should().Be("fake-encoder");
    }

    [Fact]
    public void WithoutARecordingTheTimelineStartsAndNothingIsRecorded()
    {
        using TestLayer layer = Begin();
        FrameClock frames = _pipeline.Start(encoders: null, _titles.Add);

        _pipeline.RecordFrame(0);
        _pipeline.StopIntake();
        _pipeline.Finish();

        frames.OriginTimestamp.Should().Be(_clock.GetTimestamp());
        _pipeline.IsRecording.Should().BeFalse();
        _pipeline.EncoderName.Should().BeNull();
        _pipeline.RecordingError.Should().BeNull();
    }

    [Fact]
    public void ASecondRecordingCannotStartWhileOneIsAttachedAndArgumentsAreRequired()
    {
        using TestLayer layer = Begin();
        Start();

        Action again = () => _pipeline.Start(() => _encoder, _titles.Add);
        Action reset = _pipeline.Reset;

        again.Should().Throw<InvalidOperationException>().WithMessage("A recording is already attached.");
        reset.Should().Throw<InvalidOperationException>().WithMessage("A prior recording has not finished.");
        ((Action)(() => _pipeline.Start(null, null!))).Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData(5)]
    [InlineData(4)]
    public void FrameTimestampsMustIncrease(long next)
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(5);

        Action record = () => _pipeline.RecordFrame(next);

        record.Should().Throw<ArgumentException>().WithMessage("Recording timestamps must increase.*");
    }

    [Fact]
    public void AFrameTheBusyEncoderCannotTakeIsDroppedAndItsGapIsFilledWithTheHeldFrame()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        bool ready = false;
        _encoder.Ready = () => ready;

        _pipeline.RecordFrame(1);
        _pipeline.RecordFrame(2);
        _pipeline.DroppedFrames.Should().Be(2);
        ready = true;
        _pipeline.RecordFrame(3);

        _encoder.Calls.Should().Equal("capture 0", "held 1", "held 2", "capture 3");
        _encoder.LastFps.Should().Be(60);
        _pipeline.AcceptedFrames.Should().Be(2);
        _pipeline.EncodedFrames.Should().Be(4);
    }

    [Fact]
    public void AnEncoderThatBecomesBusyDuringTheHeldFillDropsTheFrameAndTheFillContinuesLater()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _encoder.Ready = () => _encoder.Submitted.Count < 3;

        _pipeline.RecordFrame(5);
        _encoder.Calls.Should().Equal("capture 0", "held 1", "held 2");
        _encoder.Ready = () => true;
        _pipeline.RecordFrame(6);

        _encoder.Calls.Should().Equal("capture 0", "held 1", "held 2", "held 3", "held 4", "held 5", "capture 6");
        _pipeline.DroppedFrames.Should().Be(1);
    }

    [Fact]
    public void AGapIsFilledAtMostEightHeldFramesPerSubmissionAndCompletedOnFinish()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.RecordFrame(600);

        _encoder.Captured.Should().Equal([0L], "frame 600 is dropped behind the eight held copies");
        _encoder.Submitted.Should().Equal(Enumerable.Range(0, 9).Select(frame => (long)frame));
        _pipeline.EncodedFrames.Should().Be(9);

        _pipeline.Finish();

        _encoder.Submitted.Should().Equal(Enumerable.Range(0, 601).Select(frame => (long)frame));
        _pipeline.EncodedFrames.Should().Be(601);
        _pipeline.AcceptedFrames.Should().Be(1);
        _encoder.Calls[^1].Should().Be("end video");
        _encoder.Closes.Should().Be(1, "finishing closes the encoder");
        _pipeline.RecordingError.Should().BeNull();
        _pipeline.IsRecording.Should().BeFalse();
    }

    [Fact]
    public void FinishingEndsTheVideoExtendsTheSilenceToTheEndOfTheLastFrameAndFinalizesOnAWorker()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.RecordFrame(60);
        long silentBeforeFinish = _encoder.AacInput.Writes.Sum(write => (long)write.Frames);
        silentBeforeFinish.Should().BeGreaterThan(0).And.BeLessThanOrEqualTo(48_000, "silence reaches frame 60's sample position in bounded steps");

        _pipeline.Finish();

        _encoder.AacInput.Writes.Should().OnlyContain(write => write.Silent);
        _encoder.AacInput.Writes.Sum(write => (long)write.Frames).Should().Be(61 * 800, "silence runs to the end of frame 60");
        _encoder.AacInput.Writes.Select(write => write.Position).Should().BeInAscendingOrder();
        _encoder.AacInput.Writes[0].Position.Should().Be(0);
        _encoder.AacInput.Ended.Should().BeTrue();
        _encoder.FinishThread.Should().NotBeNull().And.NotBeSameAs(Thread.CurrentThread, "the native finalization runs off the recording's thread");
        _encoder.FinishedOnThePool.Should().BeFalse("the blocking finalization must not take a thread-pool thread");
        _encoder.Closes.Should().Be(1);
    }

    [Fact]
    public void AnEncoderThatTakesNoHeldFrameForFiveSecondsFailsWithTheDrainTraceAndIsReleased()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.RecordFrame(1);
        _encoder.Ready = () => false;
        _pipeline.RecordFrame(2);
        long started = _clock.GetTimestamp();

        _pipeline.Finish();

        _pipeline.RecordingError.Should().StartWith("The video encoder took no held frame for five seconds while the held frames drained. Drain trace:\nS0 drain start at 0.0 ms: ")
            .And.Contain(_pipeline.LastDrainTrace);
        _clock.GetElapsedTime(started).Should().BeGreaterThan(TimeSpan.FromSeconds(5)).And.BeLessThan(TimeSpan.FromSeconds(5.01));
        _encoder.Calls.Should().NotContain("end video");
        _encoder.FinishEntered.IsSet.Should().BeFalse();
        _encoder.Closes.Should().Be(1);
        _titles.Should().Equal(RecordingPipeline.FailedTitle + _pipeline.RecordingError);
    }

    [Fact]
    public void ADrainStalledWhileAudioIsWithheldShowsBothInputsAtTheStartEveryQuarterSecondAndAtTheTimeout()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.AudioStarted(2, RecordingAudioTimeline.SampleRate);
        _encoder.AacInput.Ready = false;
        _pipeline.AudioPacket(Packet480, 480, 5_000);
        _pipeline.RecordFrame(1);
        _encoder.Ready = () => false;
        _pipeline.RecordFrame(2);

        _pipeline.Finish();

        string[] lines = _pipeline.LastDrainTrace!.Split('\n');
        _pipeline.RecordingError.Should().Contain(_pipeline.LastDrainTrace);
        lines[0].Should().Be("S0 drain start at 0.0 ms: video submitted=3, accepted=2, encoded=2, last encoded frame=1 (ends 0.033 s), frames to drain=1, dropped=1, video ready=False (busy); audio queued=1 packets/480 frames, accepted to 0 samples (0.000 s), silence target=2400 complete=False, ready=False, ended=False", "the silence reaches the end of the last frame before the held frames drain");
        lines[^1].Should().Match("S1 drain stalled at 50??.? ms: video submitted=3, accepted=2, encoded=2, * frames to drain=1, * video ready=False (busy); audio queued=1 packets/480 frames, * ready=False, ended=False");
        string[] trace = lines[1..^1];
        trace.Should().HaveCount(20).And.OnlyContain(line => line.StartsWith("drain at ", StringComparison.Ordinal) && line.Contains("video ready=False", StringComparison.Ordinal) && line.Contains("audio queued=1 packets/480 frames", StringComparison.Ordinal));
        trace.Select(ElapsedMilliseconds).Should().Equal(Enumerable.Range(1, 20).Select(step => step * 250d));
    }

    [Fact]
    public void ADrainSlowerThanFiveSecondsCompletesWhileTheEncoderKeepsTakingHeldFrames()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.RecordFrame(600);
        long started = _clock.GetTimestamp();
        _encoder.Ready = () => (long)_clock.GetElapsedTime(started).TotalMilliseconds % 100 == 0;

        _pipeline.Finish();

        _pipeline.RecordingError.Should().BeNull("the encoder took eight held frames every 100 ms");
        _clock.GetElapsedTime(started).Should().BeGreaterThan(TimeSpan.FromSeconds(7), "592 held frames at eight per 100 ms");
        string[] lines = _pipeline.LastDrainTrace!.Split('\n');
        long[] encoded = lines.Select(EncodedCount).ToArray();
        encoded[0].Should().Be(9, "frame 0 and eight held copies were encoded before the drain");
        encoded.Should().BeInAscendingOrder();
        lines[^1].Should().StartWith("drained at ").And.Contain("encoded=601, ");
        _encoder.Calls.Should().Contain("end video");
    }

    [Fact]
    public void ADrainFailsFiveSecondsAfterTheEncoderTookItsLastHeldFrame()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.RecordFrame(600);
        long started = _clock.GetTimestamp();
        _encoder.Ready = () => _clock.GetElapsedTime(started) < TimeSpan.FromSeconds(1) && (long)_clock.GetElapsedTime(started).TotalMilliseconds % 100 == 0;

        _pipeline.Finish();

        _pipeline.RecordingError.Should().StartWith("The video encoder took no held frame for five seconds while the held frames drained.");
        _clock.GetElapsedTime(started).Should().BeGreaterThan(TimeSpan.FromSeconds(5.9)).And.BeLessThan(TimeSpan.FromSeconds(5.91), "the encoder took its last held frames at 900 ms");
        long[] encoded = _pipeline.LastDrainTrace!.Split('\n').Select(EncodedCount).ToArray();
        encoded[^1].Should().BeGreaterThan(encoded[0]).And.BeLessThan(601);
        _encoder.Calls.Should().NotContain("end video");
        _encoder.Closes.Should().Be(1);
    }

    [Fact]
    public void ADrainThatCompletesKeepsItsStartAndEndSnapshots()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.RecordFrame(600);

        _pipeline.Finish();

        string[] lines = _pipeline.LastDrainTrace!.Split('\n');
        lines[0].Should().StartWith("S0 drain start at 0.0 ms: video submitted=601, accepted=1, encoded=9, ");
        lines[^1].Should().Match("drained at * ms: video submitted=601, accepted=1, encoded=601, last encoded frame=600 (ends 10.017 s), frames to drain=0, *");
    }

    [Fact]
    public void HeldFramesThatWaitOnTheAudioDrainBecauseTheAudioKeepsMovingWhileTheyWait()
    {
        using TestLayer layer = Begin();

        // Like Linux mp4mux, the encoder takes a frame only once the audio reaches its start: T4 runs 46624563544 and
        // 46624620769 timed out here when the audio advanced only after the held frames drained.
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.RecordFrame(600);
        _encoder.Ready = () => _encoder.AacInput.Writes.Sum(write => (long)write.Frames) >= _encoder.Submitted.Count * 800L;

        _pipeline.Finish();

        _pipeline.RecordingError.Should().BeNull();
        _encoder.Submitted.Should().Equal(Enumerable.Range(0, 601).Select(frame => (long)frame));
        _encoder.AacInput.Writes.Sum(write => (long)write.Frames).Should().Be(601 * 800, "silence runs to the end of frame 600");
        _encoder.AacInput.Ended.Should().BeTrue();
    }

    [Fact]
    public void ACallerWaitingForTheEncoderKeepsTheAudioMovingTowardTheLastFrame()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.RecordFrame(600);
        _encoder.Ready = () => _encoder.AacInput.Writes.Sum(write => (long)write.Frames) >= 600 * 800L;
        long written = _encoder.AacInput.Writes.Sum(write => (long)write.Frames);
        written.Should().BeLessThan(600 * 800, "one submission writes at most eight silence blocks");

        int polls = 0;
        while (!_pipeline.IsReadyForFrame())
        {
            polls++;
            polls.Should().BeLessThan(100, "every poll writes more silence");
        }

        _encoder.AacInput.Writes.Sum(write => (long)write.Frames).Should().Be(600 * 800, "the silence reaches frame 600's start");
        _encoder.Captured.Should().Equal([0L], "polling submits no frame");
    }

    [Fact]
    public void WithoutARecordingThePipelineIsNotReadyForAFrame()
    {
        using TestLayer layer = Begin();
        _pipeline.IsReadyForFrame().Should().BeFalse();
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.StopIntake();

        _pipeline.IsReadyForFrame().Should().BeFalse("a stopped recording takes no frames");
        _pipeline.Finish();
    }

    [Fact]
    public async Task AFinalizationThatExceedsThirtySecondsFailsAndTheEncoderIsReleasedOnlyAfterTheWorkerReturns()
    {
        using TestLayer layer = Begin();
        using var hold = new ManualResetEventSlim();
        _encoder.HoldFinish = hold;

        // The recording's thread is the one that starts it, so the whole recording runs on one dedicated thread.
        Task finishing = DedicatedThread.Run(() =>
        {
            Start();
            _pipeline.RecordFrame(0);
            _pipeline.Finish();
        });
        try
        {
            _encoder.FinishEntered.Wait();
            _clock.TimeoutArmed.Wait();
            _clock.Advance(TimeSpan.FromSeconds(30));
            await finishing;

            _pipeline.RecordingError.Should().StartWith("The video encoder (fake-encoder) did not finalize the recording within thirty seconds.");
            _encoder.Closes.Should().Be(0, "the worker still owns the encoder");
        }
        finally
        {
            // The held finalization waits without a limit, so it is released on every path before the hold is disposed.
            hold.Set();
        }

        // The encoder is released once its finalization returns; a pipeline that never releases it hangs here.
        _encoder.Closed.Wait();
    }

    [Fact]
    public void AFinalizationTheEncoderRefusesBecomesTheRecordingError()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _encoder.FinishResult = false;

        _pipeline.Finish();

        _pipeline.RecordingError.Should().StartWith("The video encoder (fake-encoder) could not finalize the recording. Audio samples=");
        _encoder.Closes.Should().Be(1);
    }

    [Fact]
    public void AFinalizationFailureKeepsTheEncodersErrorUnlessOneWasAlreadyKept()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _encoder.FinishFailure = new RecordingException("Cannot finalize recording: fake error.");

        _pipeline.Finish();

        _pipeline.RecordingError.Should().StartWith("Cannot finalize recording: fake error. Audio samples=");
        _titles.Should().ContainSingle();
    }

    [Fact]
    public void AFailureAfterTheFirstFrameBecomesTheRecordingErrorShownOnceAndTheRunContinuesWithoutRecording()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _encoder.CaptureFailure = new RecordingException("Cannot append recording frame: fake error.");

        _pipeline.RecordFrame(1);
        _encoder.CaptureFailure = null;
        _pipeline.RecordFrame(2);

        _pipeline.RecordingError.Should().StartWith("Cannot append recording frame: fake error. Audio samples=");
        _titles.Should().Equal(RecordingPipeline.FailedTitle + _pipeline.RecordingError);
        _encoder.Captured.Should().Equal([0L], "no frame is submitted after the recording failed");
        _pipeline.IsRecording.Should().BeTrue();
    }

    [Fact]
    public void AFailureBeforeTheFirstFrameIsARecordingStartFailure()
    {
        using TestLayer layer = Begin();
        Start();
        _encoder.CaptureFailure = new RecordingException("The encoder refused its first frame.");

        Action record = () => _pipeline.RecordFrame(0);

        record.Should().Throw<RecordingException>().WithMessage("The encoder refused its first frame. Audio samples=*").WithInnerException<RecordingException>();
        _pipeline.RecordingError.Should().BeNull();
        _titles.Should().BeEmpty();
    }

    [Fact]
    public void AnEncoderFailureFailsTheNextFrame()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _encoder.Failure = new RecordingException("Recording encoder stopped: fake error.");

        _pipeline.RecordFrame(1);

        _pipeline.RecordingError.Should().StartWith("Recording encoder stopped: fake error.");
        _encoder.Captured.Should().Equal(0);
    }

    [Fact]
    public void AnEncoderThatIsNotReadyBecauseItFailedReportsTheFailureInsteadOfDropping()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        int checks = 0;
        _encoder.Ready = () => false;

        _pipeline.RecordFrame(1);
        _pipeline.DroppedFrames.Should().Be(1);
        _encoder.Ready = () =>
        {
            checks++;
            _encoder.Failure = new RecordingException("Cannot allocate recording pixel buffer: -6660.");
            return false;
        };
        _pipeline.RecordFrame(2);

        checks.Should().Be(1);
        _pipeline.RecordingError.Should().StartWith("Cannot allocate recording pixel buffer: -6660.");
        _pipeline.DroppedFrames.Should().Be(1, "a failure is not backpressure");
    }

    [Fact]
    public void StoppingARecordingThatAcceptedNoFrameCancelsAndReleasesItWithOneStartFailure()
    {
        using TestLayer layer = Begin();
        Start();
        _encoder.Ready = () => false;
        _pipeline.RecordFrame(0);

        Action stop = _pipeline.StopIntake;

        stop.Should().Throw<RecordingException>().WithMessage(RecordingPipeline.NoVideoFrames);
        RecordingPipeline.NoVideoFrames.Should().Be("Recording could not start: the encoder accepted no video frames.");
        _encoder.Calls.Should().Equal("cancel");
        _encoder.Closes.Should().Be(1);
        _pipeline.IsRecording.Should().BeFalse();
        _pipeline.Finish();
        _pipeline.RecordingError.Should().BeNull("the start failure is reported once, by the exception");
        _encoder.Closes.Should().Be(1);
    }

    [Fact]
    public void FinishingARecordingThatAcceptedNoFrameCancelsItAndKeepsTheStartFailureAsTheRecordingError()
    {
        using TestLayer layer = Begin();
        Start();

        _pipeline.Finish();

        _encoder.Calls.Should().Equal("cancel");
        _encoder.FinishEntered.IsSet.Should().BeFalse();
        _pipeline.RecordingError.Should().Be(RecordingPipeline.NoVideoFrames);
        _titles.Should().Equal(RecordingPipeline.FailedTitle + RecordingPipeline.NoVideoFrames);
        _encoder.Closes.Should().Be(1);
    }

    [Fact]
    public void AStoppedRecordingTakesNoMoreFramesOrAudio()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);

        _pipeline.StopIntake();
        _pipeline.RecordFrame(1);
        _pipeline.AudioStarted(2, RecordingAudioTimeline.SampleRate);
        _pipeline.AudioPacket(Packet480, 480, 7_000);

        _pipeline.IsRecording.Should().BeFalse();
        _encoder.Captured.Should().Equal(0);
        _encoder.AacInput.Writes.Should().NotContain(write => !write.Silent, "no browser audio is written after the intake stopped");
        _pipeline.Finish();
        _encoder.Closes.Should().Be(1);
    }

    [Fact]
    public void BrowserAudioIsPlacedOnTheRecordingTimelineAndSilenceStopsWhileTheStreamIsActive()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.AudioStarted(2, RecordingAudioTimeline.SampleRate);
        float[] planar = [.. Enumerable.Repeat(0.25f, 480), .. Enumerable.Repeat(0.5f, 480)];

        _pipeline.AudioPacket(planar, 480, 5_000);
        _pipeline.RecordFrame(600);
        _pipeline.AudioStopped();

        _encoder.AacInput.Writes.Should().ContainSingle(write => !write.Silent).Which.Should().Be(new FakeVideoEncoder.AudioBlock(0, 480, false));
        _encoder.AacInput.Writes.Where(write => write.Silent).Should().BeEmpty("no silence is inserted while the browser stream is active");
        _pipeline.RecordFrame(660);
        _encoder.AacInput.Writes.Should().Contain(write => write.Silent, "once the stream stops, the video's time is silence again");
    }

    [Fact]
    public void AudioTheMixerQueuedWhileVideoRanLandsWhereItWasProduced_WithNoSilencePrefilledByTheVideo()
    {
        using TestLayer layer = Begin();
        FrameClock frames = _pipeline.Start(() => _encoder, _titles.Add);

        // The mixer starts with the recording; the main thread drains its first packet only after a second of video.
        _pipeline.MixerStarted();
        for (long frame = 0; frame <= 60; frame++)
        {
            _pipeline.RecordFrame(frame);
        }

        _encoder.AacInput.Writes.Should().BeEmpty("video does not pre-fill silence while the mixer's audio stream is active");
        _pipeline.AudioStarted(2, RecordingAudioTimeline.SampleRate);
        _pipeline.AudioPacket([.. Enumerable.Repeat(0.25f, 480), .. Enumerable.Repeat(0.5f, 480)], 480, OriginMilliseconds(frames) + 500);
        _pipeline.Finish();

        _encoder.AacInput.Writes.Should().ContainSingle(write => !write.Silent).Which.Should().Be(new FakeVideoEncoder.AudioBlock(24_000, 480, false), "the packet was produced 0.5 s after the origin");
        _encoder.AacInput.Writes.Where(write => write.Silent && write.Position < 24_000).Sum(write => (long)write.Frames).Should().Be(24_000);
    }

    [Fact]
    public void TheMixersSilenceMovesTheTrackOnWhileItsStreamIsActive_AndTheNextSoundFollowsItUntrimmed()
    {
        using TestLayer layer = Begin();
        FrameClock frames = _pipeline.Start(() => _encoder, _titles.Add);
        _pipeline.MixerStarted();
        _pipeline.RecordFrame(0);
        _pipeline.AudioStarted(2, RecordingAudioTimeline.SampleRate);
        _pipeline.AudioPacket([.. Enumerable.Repeat(0.25f, 480), .. Enumerable.Repeat(0.5f, 480)], 480, OriginMilliseconds(frames) + 100);

        // The mixer was silent from the packet's end (110 ms) to 1 s: the track is silence to 48 000 samples.
        _pipeline.AudioSilentThrough(OriginMilliseconds(frames) + 1000);

        _encoder.AacInput.Writes.Sum(write => (long)write.Frames).Should().BeGreaterThan(5_280, "the track moves on past the packet's end with no further packet; an encoder that interleaves its tracks takes video only as far as the audio reaches");
        _pipeline.AudioPacket([.. Enumerable.Repeat(0.25f, 480), .. Enumerable.Repeat(0.5f, 480)], 480, OriginMilliseconds(frames) + 1000);
        _pipeline.Finish();

        _pipeline.RecordingError.Should().BeNull();
        _encoder.AacInput.Writes.Where(write => !write.Silent).Should().Equal(
            [new FakeVideoEncoder.AudioBlock(4_800, 480, false), new FakeVideoEncoder.AudioBlock(48_000, 480, false)],
            "each sound lands where it was produced, the one after the silence whole");
    }

    [Fact]
    public void TheMixersSilenceNeverMovesTheTrackBack()
    {
        using TestLayer layer = Begin();
        FrameClock frames = _pipeline.Start(() => _encoder, _titles.Add);
        _pipeline.MixerStarted();
        _pipeline.AudioStarted(2, RecordingAudioTimeline.SampleRate);
        _pipeline.AudioPacket([.. Enumerable.Repeat(0.25f, 480), .. Enumerable.Repeat(0.5f, 480)], 480, OriginMilliseconds(frames) + 100);

        _pipeline.AudioSilentThrough(OriginMilliseconds(frames) + 50);
        _pipeline.AudioPacket([.. Enumerable.Repeat(0.25f, 480), .. Enumerable.Repeat(0.5f, 480)], 480, OriginMilliseconds(frames) + 110);

        _encoder.AacInput.Writes.Where(write => !write.Silent).Should().Equal(
            [new FakeVideoEncoder.AudioBlock(4_800, 480, false), new FakeVideoEncoder.AudioBlock(5_280, 480, false)],
            "a silence that ended before the track's audio changes nothing");
    }

    [Fact]
    public void AudioProducedJustBeforeSilenceTheVideoAlreadyCommittedIsTrimmedThere_NotAFailure()
    {
        using TestLayer layer = Begin();
        FrameClock frames = _pipeline.Start(() => _encoder, _titles.Add);

        // No audio stream yet: frame 72 commits silence up to 1.2 s (57 600 samples).
        for (long frame = 0; frame <= 72; frame++)
        {
            _pipeline.RecordFrame(frame);
        }

        _pipeline.AudioStarted(2, RecordingAudioTimeline.SampleRate);
        _pipeline.AudioPacket([.. Enumerable.Repeat(0.25f, 480), .. Enumerable.Repeat(0.5f, 480)], 480, OriginMilliseconds(frames) + 1199);
        _pipeline.Finish();

        _pipeline.RecordingError.Should().BeNull();
        _encoder.AacInput.Writes.Should().ContainSingle(write => !write.Silent).Which.Should().Be(new FakeVideoEncoder.AudioBlock(57_600, 432, false), "the 48 samples before the committed silence's end are trimmed");
    }

    [Fact]
    public void MixerStarted_WithoutARecording_DoesNothing()
    {
        using TestLayer layer = Begin();
        _pipeline.MixerStarted();
        _pipeline.RecordingError.Should().BeNull();
    }

    [Fact]
    public void APacketTheTrackRefusesBecomesTheRecordingErrorWithItsFiguresAndLaterPacketsAreSkipped()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.AudioStarted(1, RecordingAudioTimeline.SampleRate);

        _pipeline.AudioPacket(new float[480], 480, 10);
        _pipeline.AudioStarted(2, RecordingAudioTimeline.SampleRate);
        _pipeline.AudioPacket(Packet480, 480, 20);

        _pipeline.RecordingError.Should().StartWith("Recording audio requires the configured 48 kHz stereo browser output. " + Packet);
        _pipeline.AudioError.Should().BeNull();
        _encoder.AacInput.Writes.Should().NotContain(write => !write.Silent, "a refused packet and every later one are skipped");
    }

    [Fact]
    public void WithoutARecordingBrowserAudioIsNotRecordedAndAFailureIsKeptOnlyAsTheAudioError()
    {
        using TestLayer layer = Begin();
        _pipeline.AudioStarted(2, RecordingAudioTimeline.SampleRate);
        _pipeline.AudioPacket(Packet480, 480, 7_000);
        _pipeline.AudioStopped();
        _pipeline.AudioFailed("The output failed.");

        _pipeline.RecordingError.Should().BeNull();
        _pipeline.AudioError.Should().Be("The output failed.");
    }

    [Fact]
    public void AudioErrorsKeepTheFirstFailureAndBecomeTheRecordingErrorWhileARecordingIsAttached()
    {
        using TestLayer layer = Begin();
        Start();

        _pipeline.AudioFailed("The first stream failed.");
        _pipeline.AudioFailed("A later stream failed.");

        _pipeline.AudioError.Should().Be("The first stream failed.");
        _pipeline.RecordingError.Should().Be("The first stream failed.");
        _titles.Should().Equal(RecordingPipeline.FailedTitle + "The first stream failed.");
    }

    [Fact]
    public void ResetClearsTheFailuresAndCountersOfTheLastRun()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.AudioFailed("The output failed.");
        _pipeline.Finish();

        _pipeline.Reset();

        _pipeline.AudioError.Should().BeNull();
        _pipeline.RecordingError.Should().BeNull();
        _pipeline.EncoderName.Should().BeNull();
        _pipeline.AcceptedFrames.Should().Be(0);
        _pipeline.EncodedFrames.Should().Be(0);
        _pipeline.DroppedFrames.Should().Be(0);
        _pipeline.LastDrainTrace.Should().BeNull();
    }

    [Fact]
    public void TheRecordingRefusesEveryCallFromAnotherThread()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        Exception?[] failures = [];

        var other = new Thread(() => failures =
        [
            Record.Exception(() => _pipeline.RecordFrame(1)),
            Record.Exception(_pipeline.StopIntake),
            Record.Exception(_pipeline.Finish),
            Record.Exception(() => _pipeline.AudioStarted(2, RecordingAudioTimeline.SampleRate)),
            Record.Exception(() => _pipeline.AudioPacket(Packet480, 480, 7_000)),
            Record.Exception(_pipeline.AudioStopped),
            Record.Exception(() => _pipeline.AudioFailed("The output failed.")),
        ]) { IsBackground = true };
        other.Start();

        other.Join();
        failures.Should().HaveCount(7).And.OnlyContain(failure => failure is InvalidOperationException && failure.Message == "The recording must stay on the thread that started it.");
        _pipeline.IsRecording.Should().BeTrue();
        _encoder.Closes.Should().Be(0);
    }

    [Fact]
    public void FramesAreSubmittedAtTheTimelinesRate()
    {
        using TestLayer layer = Begin();
        _pipeline.Start(() => _encoder, _titles.Add, framesPerSecond: 50);

        _pipeline.RecordFrame(100);

        _encoder.LastFps.Should().Be(50);
    }

    private static double ElapsedMilliseconds(string traceLine) =>
        double.Parse(Between(traceLine, " at ", " ms:"), CultureInfo.InvariantCulture);

    private static long EncodedCount(string traceLine) =>
        long.Parse(Between(traceLine, " encoded=", ","), CultureInfo.InvariantCulture);

    private static string Between(string text, string before, string after)
    {
        int start = text.IndexOf(before, StringComparison.Ordinal) + before.Length;
        return text[start..text.IndexOf(after, start, StringComparison.Ordinal)];
    }

    private void Start() => _pipeline.Start(() => _encoder, _titles.Add);

    /// <summary>Begins the test's layer: the pipeline gets this test's clock and encoder, and any other service fails.</summary>
    private TestLayer Begin() => TestLookup.Begin(Unfaked.Fail).Use<TimeProvider>(_clock).Use<IVideoEncoder>(_encoder);

    private long OriginMilliseconds(FrameClock frames) => frames.OriginTimestamp / (_clock.TimestampFrequency / 1000);
}
