// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Desktop.Recording;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The recording's audio hand-off: the browser's packets, start, stop and ends of silence reach the recording's side in
/// the order they came; with no room, a packet or a mark is dropped and reported apart, a start or a stop takes the room
/// kept for it, and a stop with no room at all still reaches the recording, after everything before it. One thread plays
/// both sides, so nothing here waits on time.
/// </summary>
public sealed class RecordingAudioHandOffTests
{
    // Room for 4 packets: 12 blocks, of which 8 are kept for a start or a stop.
    private const int Blocks = 4 + RecordingAudioHandOff.ReservedForMarks;

    private const string OnePacketDropped = "failed 1 browser audio packets were dropped because the recording's thread fell behind.";

    private const string OneMarkDropped = "failed 1 browser audio stream marks (a start, a stop or an end of silence) were dropped because the recording's thread fell behind.";

    [Fact]
    public void TheStreamReachesTheRecordingInTheOrderItCame()
    {
        var handOff = new RecordingAudioHandOff(64, Blocks, 8);
        var heard = new Heard();
        handOff.Started(2, 48_000);
        handOff.Packet([1f, 2f, -1f, -2f], 2, 10);
        handOff.SilentThrough(20);
        handOff.Packet([3f, -3f], 1, 30);
        handOff.Stopped();

        handOff.Drain(heard);

        heard.Said.Should().Equal("started 2 48000", "packet 2 10 1,2,-1,-2", "silent 20", "packet 1 30 3,-3", "stopped");
    }

    [Fact]
    public void APacketWithNoRoomIsDroppedAndReported_AndAStopStillTakesTheRoomKeptForIt()
    {
        var handOff = new RecordingAudioHandOff(64, Blocks, 8);
        var heard = new Heard();
        for (int packet = 0; packet < 5; packet++)
        {
            handOff.Packet([packet + 1, -(packet + 1)], 1, packet);
        }

        handOff.Stopped();
        handOff.Drain(heard);

        heard.Said.Should().Equal("packet 1 0 1,-1", "packet 1 1 2,-2", "packet 1 2 3,-3", "packet 1 3 4,-4", "stopped", OnePacketDropped);
    }

    [Fact]
    public void AnEndOfSilenceWithNoRoomIsReportedAsADroppedMark()
    {
        var handOff = new RecordingAudioHandOff(64, Blocks, 8);
        var heard = new Heard();
        for (int packet = 0; packet < 4; packet++)
        {
            handOff.Packet([packet + 1, -(packet + 1)], 1, packet);
        }

        handOff.SilentThrough(9);
        handOff.Drain(heard);

        heard.Said.Should().HaveCount(5).And.EndWith(OneMarkDropped);
        heard.Said.Should().NotContain(said => said.StartsWith("silent", StringComparison.Ordinal));
    }

    [Fact]
    public void AStopWithNoRoomAtAllReachesTheRecordingAfterEverythingBeforeIt_AndNothingAfterItIsTaken()
    {
        var handOff = new RecordingAudioHandOff(64, Blocks, 8);
        var heard = new Heard();
        for (int packet = 0; packet < 4; packet++)
        {
            handOff.Packet([packet + 1, -(packet + 1)], 1, packet);
        }

        for (int stop = 0; stop < RecordingAudioHandOff.ReservedForMarks; stop++)
        {
            handOff.Stopped();
        }

        // The queue is full: this stop waits, and the start and packet after it are refused, not queued ahead of it.
        handOff.Stopped();
        handOff.Started(2, 48_000);
        handOff.Packet([7f, -7f], 1, 7);
        handOff.Drain(heard);

        string[] expected =
        [
            "packet 1 0 1,-1", "packet 1 1 2,-2", "packet 1 2 3,-3", "packet 1 3 4,-4",
            .. Enumerable.Repeat("stopped", RecordingAudioHandOff.ReservedForMarks + 1),
            OnePacketDropped, OneMarkDropped,
        ];
        heard.Said.Should().Equal(expected);

        heard.Said.Clear();
        handOff.Started(2, 48_000);
        handOff.Packet([8f, -8f], 1, 8);
        handOff.Drain(heard);
        heard.Said.Should().Equal("started 2 48000", "packet 1 8 8,-8");
    }

    [Fact]
    public void WhileTheReaderHandsOverAStopThatHadNoRoom_TheWriterOnItsOwnThreadIsRefused_SoNothingComesBeforeTheStop()
    {
        var handOff = new RecordingAudioHandOff(64, Blocks, 8);
        using var inLateStop = new ManualResetEventSlim();
        using var written = new ManualResetEventSlim();
        var heard = new Heard();

        // The late stop is the reserve's ninth: the reader holds there while the writer, on this thread, writes a new stream.
        heard.OnStopped = count =>
        {
            if (count == RecordingAudioHandOff.ReservedForMarks + 1)
            {
                inLateStop.Set();
                written.Wait();
            }
        };
        for (int packet = 0; packet < 4; packet++)
        {
            handOff.Packet([packet + 1, -(packet + 1)], 1, packet);
        }

        for (int stop = 0; stop <= RecordingAudioHandOff.ReservedForMarks; stop++)
        {
            handOff.Stopped();
        }

        var reader = new Thread(() => handOff.Drain(heard));
        reader.Start();
        inLateStop.Wait();
        handOff.Started(2, 48_000);
        handOff.Packet([9f, -9f], 1, 9);
        written.Set();
        reader.Join();
        handOff.Drain(heard);

        heard.Said.Should().NotContain(said => said.StartsWith("started", StringComparison.Ordinal) || said.StartsWith("packet 1 9", StringComparison.Ordinal), "what the writer wrote while the late stop was being handed over was refused, not queued ahead of it");
        heard.Said.Where(said => string.Equals(said, "stopped", StringComparison.Ordinal)).Should().HaveCount(RecordingAudioHandOff.ReservedForMarks + 1);
        heard.Said.Should().Contain([OnePacketDropped, OneMarkDropped]);
    }

    // What the recording's side heard, in order.
    private sealed class Heard : IRecordingAudioReceiver
    {
        internal List<string> Said { get; } = [];

        // Called on each stop with how many stops were heard so far, on the reader's thread.
        internal Action<int>? OnStopped { get; set; }

        public void Started(int channels, int sampleRate) => Said.Add(string.Create(CultureInfo.InvariantCulture, $"started {channels} {sampleRate}"));

        public void Packet(ReadOnlySpan<float> planarSamples, int frames, long pts) =>
            Said.Add(string.Create(CultureInfo.InvariantCulture, $"packet {frames} {pts} {string.Join(',', planarSamples.ToArray().Select(sample => sample.ToString(CultureInfo.InvariantCulture)))}"));

        public void SilentThrough(long pts) => Said.Add(string.Create(CultureInfo.InvariantCulture, $"silent {pts}"));

        public void Stopped()
        {
            Said.Add("stopped");
            OnStopped?.Invoke(Said.Count(said => string.Equals(said, "stopped", StringComparison.Ordinal)));
        }

        public void Failed(string message) => Said.Add("failed " + message);
    }
}
