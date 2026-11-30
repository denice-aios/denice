// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Desktop.Recording;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>The shared desktop forwarding of drained browser audio to the recorder, through a fake recorder on every OS.</summary>
public sealed class RecorderAudioForwarderTests
{
    // One drained 480-frame stereo packet, planar.
    private static readonly float[] Packet480 = new float[480 * 2];

    private readonly RecorderAudioForwarder _forwarder = RecorderAudioForwarder.Create(new Lock());
    private readonly FakeRecorder _recorder = new();

    [Fact]
    public void Packets_ReachTheRecorder_WithTheStartedFormat()
    {
        _forwarder.Attach(_recorder);
        _forwarder.Started(2, 48000);
        _forwarder.Packet(Packet480, 480, 7000);
        _forwarder.Stopped();

        Assert.Equal(["begin", "append 960 2 480 48000 7000", "end"], _recorder.Calls);
        Assert.Null(_forwarder.RecordingError);
    }

    [Fact]
    public void MixerStarted_BeginsTheAttachedRecordersAudioStream_BeforeAnyPacketIsDrained()
    {
        _forwarder.MixerStarted();
        Assert.Empty(_recorder.Calls);

        _forwarder.Attach(_recorder);
        _forwarder.MixerStarted();

        Assert.Equal(["begin"], _recorder.Calls);
    }

    [Fact]
    public void WithoutARecorder_NothingIsForwardedAndNoFailureIsRecorded()
    {
        _forwarder.Started(2, 48000);
        _forwarder.Packet(Packet480, 480, 7000);
        _forwarder.Stopped();
        _forwarder.Failed("The output failed.");

        Assert.Empty(_recorder.Calls);
        Assert.Null(_forwarder.RecordingError);
        Assert.Equal("The output failed.", _forwarder.AudioError);
    }

    [Fact]
    public void Packets_AreSkipped_OnceTheRecordingNoLongerAcceptsAudio()
    {
        _forwarder.Attach(_recorder);
        _forwarder.IsRecording = false;
        _forwarder.Started(2, 48000);
        _forwarder.Packet(Packet480, 480, 7000);
        _forwarder.Stopped();

        Assert.Equal(["begin", "end"], _recorder.Calls);
    }

    [Fact]
    public void ARefusedPacket_BecomesTheRecordingFailure_AndLaterPacketsAreSkipped()
    {
        _forwarder.Attach(_recorder);
        _forwarder.Started(2, 48000);
        _recorder.Failure = new IOException("The encoder refused audio.");
        _forwarder.Packet(Packet480, 480, 7000);
        _recorder.Failure = null;
        _forwarder.Packet(Packet480, 480, 7010);

        Assert.Equal("The encoder refused audio.", _forwarder.RecordingError);
        Assert.Equal(["begin"], _recorder.Calls);
        Assert.Null(_forwarder.AudioError);
    }

    [Fact]
    public void AudioErrors_KeepTheFirstFailure_AndBecomeTheRecordingFailureOnlyWhileRecording()
    {
        _forwarder.Attach(_recorder);
        _forwarder.RecordingError = "The video encoder stopped.";
        _forwarder.Failed("The first stream failed.");
        _forwarder.Failed("A later stream failed.");

        Assert.Equal("The first stream failed.", _forwarder.AudioError);
        Assert.Equal("The video encoder stopped.", _forwarder.RecordingError);

        _forwarder.RecordingError = null;
        _forwarder.Failed("A third stream failed.");
        Assert.Equal("A third stream failed.", _forwarder.RecordingError);
        Assert.Equal("The first stream failed.", _forwarder.AudioError);
    }

    [Fact]
    public void Detach_StopsForwardingAndRecordingFailures()
    {
        _forwarder.Attach(_recorder);
        Assert.True(_forwarder.IsRecording);
        _forwarder.Detach();

        Assert.False(_forwarder.IsRecording);
        _forwarder.Started(2, 48000);
        _forwarder.Packet(Packet480, 480, 7000);
        _forwarder.Failed("The output failed.");

        Assert.Empty(_recorder.Calls);
        Assert.Null(_forwarder.RecordingError);
    }

    [Fact]
    public void Reset_ClearsBothFailures()
    {
        _forwarder.Attach(_recorder);
        _forwarder.Failed("The output failed.");
        _forwarder.Reset();

        Assert.Null(_forwarder.AudioError);
        Assert.Null(_forwarder.RecordingError);
    }

    [Fact]
    public void Arguments_AreRequired()
    {
        Assert.Throws<ArgumentNullException>(() => RecorderAudioForwarder.Create(null!));
        Assert.Throws<ArgumentNullException>(() => _forwarder.Attach(null!));
        Assert.Throws<ArgumentNullException>(() => _forwarder.RecordVideo(null!, () => true, IsIOException));
        Assert.Throws<ArgumentNullException>(() => _forwarder.RecordVideo(() => { }, null!, IsIOException));
        Assert.Throws<ArgumentNullException>(() => _forwarder.RecordVideo(() => { }, () => true, null!));
        Assert.Throws<ArgumentNullException>(() => _forwarder.FinishRecording(null!, IsIOException));
        Assert.Throws<ArgumentNullException>(() => _forwarder.FinishRecording(() => { }, null!));
    }

    [Fact]
    public void Video_IsSubmittedOnlyWhileAnAttachedRecordingAcceptsFramesWithoutAFailure()
    {
        int submitted = 0;
        _forwarder.RecordVideo(() => submitted++, () => true, IsIOException);
        Assert.Equal(0, submitted);

        _forwarder.Attach(_recorder);
        _forwarder.RecordVideo(() => submitted++, () => true, IsIOException);
        Assert.Equal(1, submitted);

        _forwarder.RecordingError = "The browser audio failed.";
        _forwarder.RecordVideo(() => submitted++, () => true, IsIOException);
        _forwarder.RecordingError = null;
        _forwarder.StopRecording(1);
        _forwarder.RecordVideo(() => submitted++, () => true, IsIOException);

        Assert.Equal(1, submitted);
    }

    [Fact]
    public void AVideoFailureAfterTheFirstFrame_BecomesTheRecordingFailure_AndLaterFramesAndAudioAreSkipped()
    {
        _forwarder.Attach(_recorder);
        _forwarder.Started(2, 48000);
        _forwarder.RecordVideo(() => throw new IOException("The encoder retained every GPU sample."), () => true, IsIOException);
        int submitted = 0;
        _forwarder.RecordVideo(() => submitted++, () => true, IsIOException);
        _forwarder.Packet(Packet480, 480, 7000);

        Assert.Equal("The encoder retained every GPU sample.", _forwarder.RecordingError);
        Assert.Equal(0, submitted);
        Assert.Equal(["begin"], _recorder.Calls);
    }

    [Fact]
    public void AVideoFailureBeforeTheFirstFrame_IsARecordingStartFailure_AndPropagates()
    {
        _forwarder.Attach(_recorder);

        IOException failure = Assert.Throws<IOException>(() => _forwarder.RecordVideo(() => throw new IOException("The encoder refused its first frame."), () => false, IsIOException));

        Assert.Equal("The encoder refused its first frame.", failure.Message);
        Assert.Null(_forwarder.RecordingError);
    }

    [Fact]
    public void AnExceptionThatIsNotTheRecordersOwnFailure_Propagates()
    {
        _forwarder.Attach(_recorder);

        Assert.Throws<InvalidOperationException>(() => _forwarder.RecordVideo(() => throw new InvalidOperationException("A frame out of order."), () => true, IsIOException));
        Assert.Null(_forwarder.RecordingError);
    }

    [Fact]
    public void StoppingARecordingWithNoVideoFrame_IsAStartFailure_AndTheRecordingTakesNoMoreAudio()
    {
        _forwarder.Attach(_recorder);
        _forwarder.Started(2, 48000);

        IOException failure = Assert.Throws<IOException>(() => _forwarder.StopRecording(0));
        _forwarder.Packet(Packet480, 480, 7000);

        Assert.Equal(RecorderAudioForwarder.NoVideoFrames, failure.Message);
        Assert.Equal("Recording could not start: the encoder accepted no video frames.", RecorderAudioForwarder.NoVideoFrames);
        Assert.False(_forwarder.IsRecording);
        Assert.Equal(["begin"], _recorder.Calls);
    }

    [Fact]
    public void StoppingWithoutARecorder_ChangesNothing()
    {
        _forwarder.StopRecording(0);

        Assert.Null(_forwarder.RecordingError);
    }

    [Fact]
    public void Finishing_FinalizesOnceWithTheGateHeld_ThenDetaches()
    {
        var gate = new Lock();
        RecorderAudioForwarder forwarder = RecorderAudioForwarder.Create(gate);
        forwarder.Attach(_recorder);
        bool heldWhileFinishing = false;
        bool acceptedAudioWhileFinishing = true;

        forwarder.FinishRecording(
            () =>
            {
                heldWhileFinishing = gate.IsHeldByCurrentThread;
                acceptedAudioWhileFinishing = forwarder.IsRecording;
            },
            IsIOException);
        forwarder.Started(2, 48000);
        forwarder.Packet(Packet480, 480, 7000);
        int finishedAgain = 0;
        forwarder.FinishRecording(() => finishedAgain++, IsIOException);

        Assert.True(heldWhileFinishing);
        Assert.False(acceptedAudioWhileFinishing);
        Assert.Empty(_recorder.Calls);
        Assert.Equal(0, finishedAgain);
        Assert.Null(forwarder.RecordingError);
    }

    [Fact]
    public void AFinishFailure_BecomesTheRecordingFailure_UnlessOneWasAlreadyKept()
    {
        _forwarder.Attach(_recorder);
        _forwarder.FinishRecording(() => throw new IOException("The muxer did not finish."), IsIOException);
        Assert.Equal("The muxer did not finish.", _forwarder.RecordingError);

        _forwarder.Attach(_recorder);
        _forwarder.RecordingError = "The encoder stopped mid-run.";
        _forwarder.FinishRecording(() => throw new IOException("The muxer did not finish."), IsIOException);
        Assert.Equal("The encoder stopped mid-run.", _forwarder.RecordingError);
    }

    [Fact]
    public void AFinishExceptionThatIsNotTheRecordersOwnFailure_Propagates_AndStillDetaches()
    {
        _forwarder.Attach(_recorder);

        Assert.Throws<InvalidOperationException>(() => _forwarder.FinishRecording(() => throw new InvalidOperationException("Unexpected."), IsIOException));
        _forwarder.Started(2, 48000);

        Assert.Null(_forwarder.RecordingError);
        Assert.Empty(_recorder.Calls);
    }

    private static bool IsIOException(Exception exception) => exception is IOException;

    private sealed class FakeRecorder : IRecorderAudio
    {
        internal List<string> Calls { get; } = [];

        internal IOException? Failure { get; set; }

        public void BeginAudioStream() => Calls.Add("begin");

        public void AppendAudio(ReadOnlySpan<float> planarSamples, int channels, int frames, int sampleRate, long ptsMilliseconds)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Calls.Add(string.Create(CultureInfo.InvariantCulture, $"append {planarSamples.Length} {channels} {frames} {sampleRate} {ptsMilliseconds}"));
        }

        public void EndAudioStream() => Calls.Add("end");
    }
}
