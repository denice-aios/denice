// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.CrossPlatform.Recording;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>The shared desktop forwarding of drained browser audio to the recorder, through a fake recorder on every OS.</summary>
public sealed class RecorderAudioForwarderTests
{
    private readonly RecorderAudioForwarder _forwarder = RecorderAudioForwarder.Create(new Lock());
    private readonly FakeRecorder _recorder = new();

    [Fact]
    public void Packets_ReachTheRecorder_WithTheStartedFormat()
    {
        _forwarder.Attach(_recorder);
        _forwarder.Started(2, 48000);
        _forwarder.Packet(0x1234, 480, 7000);
        _forwarder.Stopped();

        Assert.Equal(["begin", "append 4660 2 480 48000 7000", "end"], _recorder.Calls);
        Assert.Null(_forwarder.RecordingError);
    }

    [Fact]
    public void WithoutARecorder_NothingIsForwardedAndNoFailureIsRecorded()
    {
        _forwarder.Started(2, 48000);
        _forwarder.Packet(0x1234, 480, 7000);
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
        _forwarder.Packet(0x1234, 480, 7000);
        _forwarder.Stopped();

        Assert.Equal(["begin", "end"], _recorder.Calls);
    }

    [Fact]
    public void ARefusedPacket_BecomesTheRecordingFailure_AndLaterPacketsAreSkipped()
    {
        _forwarder.Attach(_recorder);
        _forwarder.Started(2, 48000);
        _recorder.Failure = new IOException("The encoder refused audio.");
        _forwarder.Packet(0x1234, 480, 7000);
        _recorder.Failure = null;
        _forwarder.Packet(0x1234, 480, 7010);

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
        _forwarder.Packet(0x1234, 480, 7000);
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
    }

    private sealed class FakeRecorder : IRecorderAudio
    {
        internal List<string> Calls { get; } = [];

        internal IOException? Failure { get; set; }

        public void BeginAudioStream() => Calls.Add("begin");

        public void AppendAudio(nint planarFloatPointers, int channels, int frames, int sampleRate, long ptsMilliseconds)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Calls.Add(string.Create(CultureInfo.InvariantCulture, $"append {planarFloatPointers} {channels} {frames} {sampleRate} {ptsMilliseconds}"));
        }

        public void EndAudioStream() => Calls.Add("end");
    }
}
