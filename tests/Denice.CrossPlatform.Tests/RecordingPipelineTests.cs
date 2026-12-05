// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Recording;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The one recording pipeline every desktop drives, against an encoder with no hardware, on every OS: the timeline's
/// origin after the encoder's start, increasing frame times, each frame at its own slot with no copy in a gap (the last
/// frame stays on screen through it), backpressure drops that keep their time gap, the audio track's silence and end,
/// finalization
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
    public void AFrameTheBusyEncoderCannotTakeIsDroppedAndTheLastFrameStaysOnScreenThroughItsGap()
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

        _encoder.Calls.Should().Equal(["capture 0", "submit 0", "capture 3"], "no copy of frame 0 fills slots 1 and 2; frame 0 is handed over once its copy finished");
        _encoder.LastFps.Should().Be(60);
        _pipeline.AcceptedFrames.Should().Be(2);
        _pipeline.DropTrace.Should().ContainSingle("one run of drops is traced once").Which.Should().StartWith("drop at 16.7 ms: video submitted=2, accepted=1, last accepted frame=0 at 0.000 s, held copies=0, pending copies=0, dropped=0, video ready=False (busy); audio ");
    }

    [Fact]
    public void AFrameOnScreenForLessThanAFragmentGetsNoCopy()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.RecordFrame(59);

        _encoder.Calls.Should().Equal(["capture 0", "submit 0", "capture 59"], "59 slots (0.983 s) is the longest a frame may stay on screen");
        _pipeline.HeldCopies.Should().Be(0);
        RecordingPipeline.LongestFrameSlots(60).Should().Be(59, "one slot under the one-second movie fragment");
        RecordingPipeline.LongestFrameSlots(50).Should().Be(49);
    }

    [Fact]
    public void AFrameOnScreenForAFragmentIsSubmittedOnceMoreJustUnderEachFragmentAndFinishingAddsNoCopy()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _pipeline.RecordFrame(60);
        _pipeline.RecordFrame(600);

        _pipeline.Finish();

        _encoder.Submitted.Should().Equal(
            [0L, 59L, 60L, 119L, 178L, 237L, 296L, 355L, 414L, 473L, 532L, 591L, 600L],
            "a frame on screen 59 slots is submitted once more, and so on through a long pause");
        _encoder.Captured.Should().Equal([0L, 60L, 600L], "every new frame goes in at its own slot");
        _pipeline.HeldCopies.Should().Be(10);
        _pipeline.AcceptedFrames.Should().Be(3);
        _encoder.Calls[^1].Should().Be("end video");
        _encoder.Closes.Should().Be(1, "finishing closes the encoder");
        _pipeline.RecordingError.Should().BeNull();
        _pipeline.IsRecording.Should().BeFalse();
    }

    [Fact]
    public void AnEncoderBusyBeforeTheCopyDropsTheFrameAndTheCopyGoesInWithTheNextOne()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        bool ready = false;
        _encoder.Ready = () => ready;

        _pipeline.RecordFrame(70);
        _pipeline.DroppedFrames.Should().Be(1);
        _encoder.Submitted.Should().Equal([0L], "a busy encoder takes neither the copy nor the frame");
        ready = true;
        _pipeline.RecordFrame(71);

        _encoder.Calls.Should().Equal(["capture 0", "submit 0", "held 59", "capture 71"], "the copy at slot 59 goes in before frame 71");
        _pipeline.HeldCopies.Should().Be(1);
    }

    [Fact]
    public void ACopyThatFillsTheEncoderDropsTheFrameAfterIt()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _encoder.Ready = () => _encoder.Submitted.Count < 2;

        _pipeline.RecordFrame(70);

        _encoder.Calls.Should().Equal(["capture 0", "submit 0", "held 59"], "the copy goes in while the encoder is ready");
        _pipeline.DroppedFrames.Should().Be(1, "frame 70 waits for the encoder the copy filled");
        _pipeline.AcceptedFrames.Should().Be(1);
    }

    [Fact]
    public void ACopyWaitsUntilTheFrameItRepeatsHasBeenHandedOverAndTheFrameAfterItIsDroppedMeanwhile()
    {
        using TestLayer layer = Begin();
        Start();
        bool copied = false;
        _encoder.CopyFinished = _ => copied;
        _pipeline.RecordFrame(0);

        _pipeline.RecordFrame(70);
        _encoder.Calls.Should().Equal(["capture 0"], "frame 0's GPU copy has not finished, so no copy of it can follow it yet");
        _pipeline.DroppedFrames.Should().Be(1, "frame 70 would leave frame 0 on screen longer than a fragment");
        copied = true;
        _pipeline.RecordFrame(71);

        _encoder.Calls.Should().Equal(["capture 0", "submit 0", "held 59", "capture 71"], "the copy follows frame 0 once it is handed over");
        _pipeline.HeldCopies.Should().Be(1);
    }

    [Fact]
    public void AudioGoesNoFurtherThan59SlotsPastTheLastVideoSampleUntilTheFrameOnScreenIsCopied()
    {
        using TestLayer layer = Begin();
        FrameClock frames = _pipeline.Start(() => _encoder, _titles.Add);
        _pipeline.MixerStarted();
        _pipeline.RecordFrame(0);
        bool ready = false;
        _encoder.Ready = () => ready;

        // Two silent seconds while no new frame comes: the busy encoder takes no copy, so the track stops at slot 59.
        _pipeline.AudioSilentThrough(OriginMilliseconds(frames) + 2000);
        Poll();
        AudioWritten().Should().BeInRange(RecordingAudioTimeline.FrameSamplePosition(59, 60) - AudioWritePlanner.SilenceBlockFrames, RecordingAudioTimeline.FrameSamplePosition(59, 60), "audio waits for the copy at slot 59");
        _encoder.Submitted.Should().Equal([0L], "frame 0 is handed over, but the busy encoder takes no copy");

        ready = true;
        Poll();
        AudioWritten().Should().Be(96_000, "with the copies in, the two silent seconds are written");

        _encoder.Calls.Should().Equal(["capture 0", "submit 0", "held 59", "held 118"], "each copy goes in after frame 0 and before the audio passes its slot");
        _pipeline.RecordFrame(119);
        _pipeline.RecordFrame(120);
        _encoder.Captured.Should().Equal([0L, 120L], "frame 119 is past: the copy at 118 shows it");
        _pipeline.DroppedFrames.Should().Be(1);
    }

    [Fact]
    public void AudioWaitsForACopyUntilTheCaptureItRepeatsHasBeenHandedOver()
    {
        using TestLayer layer = Begin();
        FrameClock frames = _pipeline.Start(() => _encoder, _titles.Add);
        _pipeline.MixerStarted();
        bool copied = false;
        _encoder.CopyFinished = _ => copied;
        _pipeline.RecordFrame(0);

        _pipeline.AudioSilentThrough(OriginMilliseconds(frames) + 2000);
        Poll();
        AudioWritten().Should().BeLessThanOrEqualTo(RecordingAudioTimeline.FrameSamplePosition(59, 60), "no copy can follow frame 0 before its GPU copy is handed over");
        _encoder.Calls.Should().Equal(["capture 0"], "no copy can be made yet");

        copied = true;
        Poll();
        AudioWritten().Should().Be(96_000);
        _encoder.Calls.Should().Equal(["capture 0", "submit 0", "held 59", "held 118"], "the copies follow frame 0 once it is handed over");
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
    public void ACallerWaitingForTheEncoderKeepsTheAudioMovingTowardTheLastFrame()
    {
        using TestLayer layer = Begin();
        Start();
        _pipeline.RecordFrame(0);
        _encoder.Ready = () => _encoder.AacInput.Writes.Sum(write => (long)write.Frames) >= 50 * 800L;
        _pipeline.RecordFrame(50);
        long written = _encoder.AacInput.Writes.Sum(write => (long)write.Frames);
        written.Should().BeLessThan(50 * 800, "one submission writes at most eight silence blocks");

        int polls = 0;
        while (!_pipeline.IsReadyForFrame())
        {
            polls++;
            polls.Should().BeLessThan(100, "every poll writes more silence");
        }

        _encoder.AacInput.Writes.Sum(write => (long)write.Frames).Should().Be(50 * 800, "the silence reaches frame 50's start");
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
        _pipeline.DroppedFrames.Should().Be(0);
        _pipeline.DropTrace.Should().BeEmpty();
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
        _pipeline.RecordFrame(101);

        _encoder.Submitted.Should().Equal([100L], "frame 100 is handed over at the next frame, once its copy finished");
        _encoder.LastFps.Should().Be(50);
    }

    [Fact]
    public void ACaptureIsHandedToTheEncoderOnlyOnceItsGpuCopyFinishedAndInOrder()
    {
        using TestLayer layer = Begin();
        Start();
        var finished = new HashSet<long>();
        _encoder.CopyFinished = finished.Contains;

        _pipeline.RecordFrame(0);
        _pipeline.RecordFrame(1);
        _pipeline.RecordFrame(2);
        _encoder.Submitted.Should().BeEmpty("no copy has finished");
        _encoder.Captured.Should().Equal([0L, 1L, 2L], "each copy was submitted without waiting");

        finished.Add(1);
        _pipeline.RecordFrame(3);
        _encoder.Submitted.Should().BeEmpty("frame 1 waits behind frame 0, whose copy has not finished");

        finished.Add(0);
        _pipeline.RecordFrame(4);
        _encoder.Submitted.Should().Equal([0L, 1L], "the finished copies are handed over oldest first");
    }

    [Fact]
    public void FinishingHandsOverEveryPendingCaptureBeforeTheVideoEnds()
    {
        using TestLayer layer = Begin();
        Start();
        int checks = 0;
        _encoder.CopyFinished = _ => ++checks > 5;
        _pipeline.RecordFrame(0);
        _pipeline.RecordFrame(1);

        _pipeline.Finish();

        _encoder.Submitted.Should().Equal(0L, 1L);
        _encoder.Calls.IndexOf("end video").Should().BeGreaterThan(_encoder.Calls.IndexOf("submit 1"), "the video ends after its last frame was handed over");
        _pipeline.RecordingError.Should().BeNull();
    }

    [Fact]
    public void FinishingFailsTheRecordingWhenAPendingCopyNeverFinishes()
    {
        using TestLayer layer = Begin();
        Start();
        _encoder.CopyFinished = _ => false;
        _pipeline.RecordFrame(0);

        _pipeline.Finish();

        _pipeline.RecordingError.Should().StartWith("The GPU did not finish the recording's copy of frame 0 within 5 s. pending copies at ");
        _encoder.Submitted.Should().BeEmpty();
        _encoder.Calls.Should().NotContain("end video");
        _encoder.Closes.Should().Be(1, "the encoder is still released");
    }

    private void Start() => _pipeline.Start(() => _encoder, _titles.Add);

    /// <summary>Begins the test's layer: the pipeline gets this test's clock and encoder, and any other service fails.</summary>
    private TestLayer Begin() => TestLookup.Begin(Unfaked.Fail).Use<TimeProvider>(_clock).Use<IVideoEncoder>(_encoder);

    // Polls as the run's frame loop does between frames: each poll writes at most eight silence blocks.
    private void Poll()
    {
        for (int poll = 0; poll < 100; poll++)
        {
            _ = _pipeline.IsReadyForFrame();
        }
    }

    private long AudioWritten() => _encoder.AacInput.Writes.Sum(write => (long)write.Frames);

    private long OriginMilliseconds(FrameClock frames) => frames.OriginTimestamp / (_clock.TimestampFrequency / 1000);
}
