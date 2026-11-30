// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.CrossPlatform.MacOS.Recording;
using Denice.CrossPlatform.Recording;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The macOS recorder's own logic against an encoder with no hardware: increasing timestamps, real-time backpressure,
/// held-frame fill, the five-second held-frame drain, the fifteen-second finalization with its deferred release, empty
/// recordings, and the silence timeline. Not hardware tests: they run on every Mac leg.
/// </summary>
public sealed class Mp4RecorderTests : IDisposable
{
    private const string Destination = "/recordings/out.mp4";
    private readonly PacingClock _clock = new();
    private readonly FakeVideoWriter _writer = new();
    private readonly FakeAudioInput _audio = new();

    public void Dispose()
    {
        _audio.Dispose();
        _writer.Dispose();
        _writer.Release();
        _clock.Dispose();
    }

    [Fact]
    public void TheWriterIsCreatedForTheDestinationAndStartedAtTheFrameRateWithTheAudioInput()
    {
        (string Path, int Width, int Height)? created = null;
        using Mp4Recorder recorder = Mp4Recorder.Create(
            Destination,
            64,
            48,
            _clock,
            30,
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
        _writer.StartedFps.Should().Be(30);
        recorder.OriginTimestamp.Should().Be(_clock.GetTimestamp());
        using IPixelBuffer? buffer = recorder.AcquireVideoBuffer(0);
        recorder.AppendVideoBuffer(buffer!, 0);
    }

    [Fact]
    public void AWriterThatCannotStartFailsWithItsErrorAndReleasesEverything()
    {
        _writer.StartResult = false;

        Action create = () => Create();

        create.Should().Throw<IOException>().WithMessage("Cannot start MP4 recording. Audio samples=0*: fake encoder error (FakeDomain 7). details");
        _writer.Disposed.IsSet.Should().BeTrue();
        _audio.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void AnAudioInputTheWriterRejectsFailsCreation()
    {
        Action create = () => Mp4Recorder.Create(Destination, 64, 64, _clock, 60, (_, _, _) => _writer, _ => throw new IOException("The MP4 writer cannot accept AAC audio."));

        create.Should().Throw<IOException>().WithMessage("*cannot accept AAC audio*");
        _writer.Disposed.IsSet.Should().BeTrue();
    }

    [Theory]
    [InlineData(5)]
    [InlineData(4)]
    public void FrameTimestampsMustIncrease(long next)
    {
        using Mp4Recorder recorder = Create();
        AppendFrame(recorder, 5);

        Action acquire = () => recorder.AcquireVideoBuffer(next);

        acquire.Should().Throw<ArgumentException>().WithMessage("Recording timestamps must increase.*");
    }

    [Fact]
    public void APoolAtItsAllocationThresholdDropsTheFrameAndCountsTheBackpressure()
    {
        using Mp4Recorder recorder = Create();
        _writer.QueuePoolStatuses(Mp4Recorder.AllocationThresholdExceeded);

        recorder.AcquireVideoBuffer(0).Should().BeNull();
        recorder.PoolBackpressureCount.Should().Be(1);
        AppendFrame(recorder, 1);

        _writer.Appended.Should().Equal(1);
    }

    [Fact]
    public void AnyOtherPoolFailureFails()
    {
        using Mp4Recorder recorder = Create();
        AppendFrame(recorder, 0);
        _writer.QueuePoolStatuses(-6660);

        Action acquire = () => recorder.AcquireVideoBuffer(1);

        acquire.Should().Throw<IOException>().WithMessage("Cannot allocate recording pixel buffer: -6660.");
    }

    [Fact]
    public void AFrameTheEncoderIsNotReadyForIsHeldAndTheNextFrameIsDroppedUntilItDrains()
    {
        using Mp4Recorder recorder = Create();
        AppendFrame(recorder, 0);
        bool ready = false;
        _writer.ReadyForVideo = () => ready;

        AppendFrame(recorder, 1);
        recorder.FramesWritten.Should().Be(1, "frame 1 waits for the encoder");
        recorder.AcquireVideoBuffer(2).Should().BeNull("a frame arriving while one is pending is dropped");

        ready = true;
        AppendFrame(recorder, 3);

        _writer.Appended.Should().Equal(0, 1, 2, 3);
        recorder.FramesWritten.Should().Be(3);
        recorder.EncodedFrames.Should().Be(4, "frame 2 is filled with a held copy of frame 1");
    }

    [Fact]
    public void ABufferCannotBeSubmittedWhileThePreviousFrameIsPending()
    {
        using Mp4Recorder recorder = Create();
        _writer.ReadyForVideo = () => false;
        AppendFrame(recorder, 0);
        using IPixelBuffer extra = FakePixelBuffer.Create(9).Reference();

        Action submit = () => recorder.AppendVideoBuffer(extra, 1);

        submit.Should().Throw<InvalidOperationException>().WithMessage("*must drain*");
        _writer.ReadyForVideo = () => true;
    }

    [Fact]
    public void AGapIsFilledWithHeldFramesAtMostEightPerSubmissionAndCompletedOnFinish()
    {
        using Mp4Recorder recorder = Create();
        AppendFrame(recorder, 0);
        AppendFrame(recorder, 600);

        recorder.FramesWritten.Should().Be(1, "frame 600 waits behind the held copies");
        recorder.EncodedFrames.Should().Be(9);

        recorder.Finish();

        recorder.EncodedFrames.Should().Be(601);
        recorder.FramesWritten.Should().Be(2);
        _writer.Appended.Should().Equal(Enumerable.Range(0, 601).Select(frame => (long)frame));
        _writer.VideoFinished.Should().BeTrue();
        _writer.Disposed.IsSet.Should().BeTrue("finishing releases the writer");
        _writer.LiveReferences.Should().Be(1, "the recorder holds the last frame until it is disposed");
        recorder.Dispose();
        _writer.LiveReferences.Should().Be(0);
    }

    [Fact]
    public void AnEncoderThatCannotDrainHeldFramesWithinFiveSecondsFails()
    {
        using Mp4Recorder recorder = Create();
        AppendFrame(recorder, 0);
        AppendFrame(recorder, 1);
        _writer.ReadyForVideo = () => false;
        AppendFrame(recorder, 2);
        long started = _clock.GetTimestamp();

        Action finish = recorder.Finish;

        finish.Should().Throw<IOException>().WithMessage($"The video encoder did not drain held frames within five seconds; recoverable fragments remain at {Destination}. Drain trace:\nS0 drain start at 0.0 ms: *\nS1 drain timeout at 5*");
        _clock.GetElapsedTime(started).Should().BeGreaterThan(TimeSpan.FromSeconds(5)).And.BeLessThan(TimeSpan.FromSeconds(5.01));
        _writer.Disposed.IsSet.Should().BeTrue();
        recorder.Dispose();
        _writer.LiveReferences.Should().Be(0, "disposing releases the held and pending frames");
    }

    [Fact]
    public void DisposingAnUnfinishedRecordingCancelsItAndReleasesEverything()
    {
        Mp4Recorder recorder = Create();
        AppendFrame(recorder, 0);

        recorder.Dispose();
        recorder.Dispose();

        _writer.Cancelled.Should().BeTrue();
        _writer.VideoFinished.Should().BeFalse("an abandoned recording is not finalized");
        _writer.Disposed.IsSet.Should().BeTrue();
        _audio.IsDisposed.Should().BeTrue();
        _writer.LiveReferences.Should().Be(0);
        recorder.Finish();
        _writer.VideoFinished.Should().BeFalse("a disposed recorder does not finish");
    }

    [Fact]
    public void ADrainStalledWhileAudioIsWithheldShowsBothInputsAtTheStartEveryQuarterSecondAndAtTheTimeout()
    {
        using Mp4Recorder recorder = Create();
        AppendFrame(recorder, 0);
        recorder.BeginAudioStream();
        _audio.Ready = false;
        AppendAudio(recorder, new float[480], new float[480], ptsMilliseconds: 5_000);
        AppendFrame(recorder, 1);
        _writer.ReadyForVideo = () => false;
        AppendFrame(recorder, 2);

        Action finish = recorder.Finish;

        IOException failure = finish.Should().Throw<IOException>().Which;
        string[] lines = recorder.LastDrainTrace!.Split('\n');
        failure.Message.Should().EndWith(recorder.LastDrainTrace);
        lines[0].Should().Match("S0 drain start at 0.0 ms: video submitted=3, accepted=2, encoded=2, last encoded frame=1 (ends 0.033 s), pending frame=2, frames to drain=1, pool backpressure=0, video ready=False, writing=True; audio queued=1 packets/480 frames, accepted to 0 samples (0.000 s), silence target=0 complete=True, ready=False, ended=False");
        lines[^1].Should().Match("S1 drain timeout at 50??.? ms: video submitted=3, accepted=2, encoded=2, * pending frame=2, frames to drain=1, * video ready=False, writing=True; audio queued=1 packets/480 frames, * ready=False, ended=False");
        string[] trace = lines[1..^1];
        trace.Should().HaveCount(20).And.OnlyContain(line => line.StartsWith("drain at ", StringComparison.Ordinal) && line.Contains("video ready=False", StringComparison.Ordinal) && line.Contains("audio queued=1 packets/480 frames", StringComparison.Ordinal));
        trace.Select(ElapsedMilliseconds).Should().Equal(Enumerable.Range(1, 20).Select(step => step * 250d));
    }

    [Fact]
    public void ADrainThatIsSlowThroughoutShowsTheEncodedCountRisingUntilTheTimeout()
    {
        using Mp4Recorder recorder = Create();
        AppendFrame(recorder, 0);
        AppendFrame(recorder, 600);
        long started = _clock.GetTimestamp();
        _writer.ReadyForVideo = () => (long)_clock.GetElapsedTime(started).TotalMilliseconds % 100 == 0;

        Action finish = recorder.Finish;

        finish.Should().Throw<IOException>();
        long[] encoded = recorder.LastDrainTrace!.Split('\n').Select(EncodedCount).ToArray();
        encoded[0].Should().Be(9, "frame 0 and eight held copies were encoded before the drain");
        encoded.Should().BeInAscendingOrder();
        encoded[^1].Should().BeGreaterThan(encoded[0]).And.BeLessThan(601);
    }

    [Fact]
    public void ADrainThatCompletesKeepsItsStartAndEndSnapshots()
    {
        using Mp4Recorder recorder = Create();
        AppendFrame(recorder, 0);
        AppendFrame(recorder, 600);

        recorder.Finish();

        string[] lines = recorder.LastDrainTrace!.Split('\n');
        lines[0].Should().StartWith("S0 drain start at 0.0 ms: video submitted=601, accepted=1, encoded=9, ");
        lines[^1].Should().Match("drained at * ms: video submitted=601, accepted=2, encoded=601, last encoded frame=600 (ends 10.017 s), pending frame=-1, frames to drain=0, *");
    }

    [Fact]
    public async Task FinalizationThatExceedsFifteenSecondsFailsAndReleasesOnlyAfterTheNativeCallReturns()
    {
        using Mp4Recorder recorder = Create();
        AppendFrame(recorder, 0);
        using var hold = new ManualResetEventSlim();
        _writer.HoldFinish = hold;

        Task finishing = Task.Run(recorder.Finish);
        try
        {
            _writer.FinishEntered.Wait();
            _clock.TimeoutArmed.Wait();
            _clock.Advance(TimeSpan.FromSeconds(15));

            IOException failure = await Assert.ThrowsAsync<IOException>(() => finishing);
            failure.Message.Should().Be($"MP4 finalization exceeded fifteen seconds; recoverable fragments remain at {Destination}");
            failure.InnerException.Should().BeOfType<TimeoutException>();
            _writer.Disposed.IsSet.Should().BeFalse("the worker still owns the writer");
            _audio.IsDisposed.Should().BeFalse();
        }
        finally
        {
            // The held native call waits without a limit, so it is released on every path before the hold is disposed.
            hold.Set();
        }

        // The writer is released once finishWriting returns; a recorder that never releases it hangs here.
        _writer.Disposed.Wait();
    }

    [Fact]
    public void AFinalizationTheEncoderReportsAsFailedFailsWithItsError()
    {
        using Mp4Recorder recorder = Create();
        AppendFrame(recorder, 0);
        _writer.FinishResult = false;

        Action finish = recorder.Finish;

        finish.Should().Throw<IOException>().WithMessage($"Cannot finalize recording; recoverable fragments remain at {Destination}. Audio samples=*: fake encoder error*");
        _writer.Disposed.IsSet.Should().BeTrue();
    }

    [Fact]
    public void ARecordingWithNoFramesIsCancelledAndRejected()
    {
        using Mp4Recorder recorder = Create();

        Action finish = recorder.Finish;

        finish.Should().Throw<IOException>().WithMessage("Recording contains no composed video frames.");
        _writer.Cancelled.Should().BeTrue();
        _writer.VideoFinished.Should().BeFalse();
        _writer.Disposed.IsSet.Should().BeTrue();
        _audio.IsDisposed.Should().BeTrue();
        recorder.Finish();
        Action acquire = () => recorder.AcquireVideoBuffer(0);
        acquire.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public void WithoutBrowserAudioTheTrackIsSilenceUpToEachFrameAndToTheEndOfTheLastFrame()
    {
        using Mp4Recorder recorder = Create();
        AppendFrame(recorder, 0);
        AppendFrame(recorder, 60);

        long silentBeforeFinish = _audio.Writes.Sum(write => (long)write.Frames);
        silentBeforeFinish.Should().BeGreaterThan(0).And.BeLessThanOrEqualTo(48_000, "silence reaches frame 60's sample position in bounded steps");

        recorder.Finish();

        _audio.Writes.Should().OnlyContain(write => write.Silent);
        _audio.Writes.Sum(write => (long)write.Frames).Should().Be(61 * 800, "silence runs to the end of frame 60");
        _audio.Writes.Select(write => write.Position).Should().BeInAscendingOrder();
        _audio.Writes[0].Position.Should().Be(0);
        _audio.Ended.Should().BeTrue();
        _audio.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void BrowserAudioIsPlacedOnTheRecordingTimelineAndSilenceStopsWhileTheStreamIsActive()
    {
        using Mp4Recorder recorder = Create();
        AppendFrame(recorder, 0);
        recorder.BeginAudioStream();
        float[] left = Enumerable.Repeat(0.25f, 480).ToArray();
        float[] right = Enumerable.Repeat(0.5f, 480).ToArray();
        AppendAudio(recorder, left, right, ptsMilliseconds: 5_000);

        AppendFrame(recorder, 600);
        recorder.EndAudioStream();

        _audio.Writes.Should().ContainSingle(write => !write.Silent).Which.Should().Be(new FakeAudioInput.AudioBlock(0, 480, false));
        _audio.Writes.Where(write => write.Silent).Should().BeEmpty("no silence is inserted while the browser stream is active");
        recorder.Finish();
    }

    [Fact]
    public void AudioTheMixerQueuedWhileVideoRanLandsWhereItWasProduced_WithNoSilencePrefilledByTheVideo()
    {
        using Mp4Recorder recorder = Create();

        // The mixer starts with the recording; the main thread drains its first packet only after a second of video.
        recorder.BeginAudioStream();
        for (long frame = 0; frame <= 60; frame++)
        {
            AppendFrame(recorder, frame);
        }

        _audio.Writes.Should().BeEmpty("video does not pre-fill silence while the mixer's audio stream is active");
        AppendAudio(recorder, Enumerable.Repeat(0.25f, 480).ToArray(), Enumerable.Repeat(0.5f, 480).ToArray(), OriginMilliseconds(recorder) + 500);
        recorder.Finish();

        _audio.Writes.Should().ContainSingle(write => !write.Silent).Which.Should().Be(new FakeAudioInput.AudioBlock(24_000, 480, false), "the packet was produced 0.5 s after the origin");
        _audio.Writes.Where(write => write.Silent && write.Position < 24_000).Sum(write => (long)write.Frames).Should().Be(24_000);
    }

    [Fact]
    public void AudioProducedJustBeforeSilenceTheVideoAlreadyCommittedIsTrimmedThere_NotAFailure()
    {
        using Mp4Recorder recorder = Create();

        // No audio stream yet: frame 72 commits silence up to 1.2 s (57 600 samples).
        for (long frame = 0; frame <= 72; frame++)
        {
            AppendFrame(recorder, frame);
        }

        AppendAudio(recorder, Enumerable.Repeat(0.25f, 480).ToArray(), Enumerable.Repeat(0.5f, 480).ToArray(), OriginMilliseconds(recorder) + 1199);
        recorder.Finish();

        _audio.Writes.Should().ContainSingle(write => !write.Silent).Which.Should().Be(new FakeAudioInput.AudioBlock(57_600, 432, false), "the 48 samples before the committed silence's end are trimmed");
    }

    [Fact]
    public void AudioThatTheTrackRejectsFailsWithTheWriterErrorAndThePacket()
    {
        using Mp4Recorder recorder = Create();
        AppendFrame(recorder, 0);
        float[] mono = new float[480];

        Action append = () => AppendAudio(recorder, mono, null, ptsMilliseconds: 10);

        append.Should().Throw<IOException>().WithMessage("Recording audio requires the configured 48 kHz stereo browser output. Audio packet: channels=1*: fake encoder error*");
    }

    [Fact]
    public void AnEncoderThatStoppedFailsTheNextFrameAndAudioIsIgnoredAfterFinish()
    {
        using Mp4Recorder recorder = Create();
        AppendFrame(recorder, 0);
        _writer.Writing = false;

        Action acquire = () => recorder.AcquireVideoBuffer(1);
        acquire.Should().Throw<IOException>().WithMessage("Recording encoder stopped. *");

        _writer.Writing = true;
        recorder.Dispose();
        AppendAudio(recorder, new float[480], new float[480], ptsMilliseconds: 10);
        _audio.Writes.Should().NotContain(write => !write.Silent);
    }

    [Fact]
    public void AnAppendTheEncoderRefusesFails()
    {
        using Mp4Recorder recorder = Create();
        _writer.AppendResult = false;

        Action append = () => AppendFrame(recorder, 0);

        append.Should().Throw<IOException>().WithMessage("Cannot append recording frame. *");
        _writer.AppendResult = true;
    }

    [Fact]
    public void CpuFramesAreCopiedIntoTheEncoderBufferAndRequireCompleteRows()
    {
        using Mp4Recorder recorder = Create();
        byte[] pixels = new byte[64 * 64 * 4];
        GCHandle pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            recorder.AppendVideo(pinned.AddrOfPinnedObject(), 64 * 4, 0);
            Action shortRows = () => recorder.AppendVideo(pinned.AddrOfPinnedObject(), (64 * 4) - 1, 1);
            Action noPixels = () => recorder.AppendVideo(0, 64 * 4, 1);
            shortRows.Should().Throw<ArgumentException>().WithMessage("Recording frames require complete BGRA rows.*");
            noPixels.Should().Throw<ArgumentException>();
            _writer.QueuePoolStatuses(Mp4Recorder.AllocationThresholdExceeded);
            recorder.AppendVideo(pinned.AddrOfPinnedObject(), 64 * 4, 2);
        }
        finally
        {
            pinned.Free();
        }

        _writer.Buffers.Should().ContainSingle().Which.Copies.Should().Be(1);
        _writer.Appended.Should().Equal(0);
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

    private static void AppendFrame(Mp4Recorder recorder, long frameIndex)
    {
        using IPixelBuffer? buffer = recorder.AcquireVideoBuffer(frameIndex);
        if (buffer is not null)
        {
            recorder.AppendVideoBuffer(buffer, frameIndex);
        }
    }

    private static void AppendAudio(Mp4Recorder recorder, float[] left, float[]? right, long ptsMilliseconds)
    {
        GCHandle first = GCHandle.Alloc(left, GCHandleType.Pinned);
        GCHandle second = GCHandle.Alloc(right ?? left, GCHandleType.Pinned);
        nint[] planes = [first.AddrOfPinnedObject(), second.AddrOfPinnedObject()];
        GCHandle channels = GCHandle.Alloc(planes, GCHandleType.Pinned);
        try
        {
            recorder.AppendAudio(channels.AddrOfPinnedObject(), right is null ? 1 : 2, left.Length, RecordingAudioTimeline.SampleRate, ptsMilliseconds);
        }
        finally
        {
            channels.Free();
            second.Free();
            first.Free();
        }
    }

    private long OriginMilliseconds(Mp4Recorder recorder) => recorder.OriginTimestamp / (_clock.TimestampFrequency / 1000);

    private Mp4Recorder Create() => Mp4Recorder.Create(Destination, 64, 64, _clock, 60, (_, _, _) => _writer, _ => _audio);
}
