// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;
using Denice.Desktop.Audio;

namespace Denice.Desktop.Recording;

/// <summary>
/// Hands the browser's audio from the main thread to the recording's thread through one <see cref="AudioBlockQueue"/>
/// made once: each packet is copied in with no allocation ([AllocationFree], which DN0118 checks), and the stream's start,
/// stop and ends of silence go in as marks, so the recording's thread reads everything in the order it came.
/// <list type="bullet">
/// <item>Room: 2 s of 48 kHz stereo, the longest the frames thread is expected to fall behind (it was held 539 ms at worst
/// in the screen probes), in 1024 blocks, of which <see cref="ReservedForMarks"/> only a start or a stop can take.</item>
/// <item>A packet or an end of silence with no room is dropped, and a start or stop past the reserve too; each kind is
/// counted and reported as the run's audio failure, apart.</item>
/// <item>A stop that is still dropped is not lost: nothing more is taken until the recording's thread has handed over
/// everything queued before it and then the stop, so the recording always gets its stop, in order.</item>
/// </list>
/// One writer (the main thread) and one reader (the recording's thread).
/// </summary>
internal sealed class RecordingAudioHandOff
{
    /// <summary>Blocks kept for a start or a stop, which a packet or an end of silence never takes.</summary>
    internal const int ReservedForMarks = 8;

    private const int Channels = 2;
    private const int SilentThroughMark = 1;
    private const int StartedMark = 2;
    private const int StoppedMark = 3;

    private readonly AudioBlockQueue _queue;
    private readonly float[] _block;
    private int _stopWaiting;
    private long _packetsRefused;
    private long _marksRefused;
    private long _stopsLate;
    private long _packetsReported;
    private long _marksReported;

    /// <summary>Initializes a new instance of the <see cref="RecordingAudioHandOff"/> class.</summary>
    /// <param name="capacitySamples">Samples held, every channel's.</param>
    /// <param name="capacityBlocks">Packets and marks held, the reserve for marks included.</param>
    /// <param name="largestPacketSamples">The most samples, every channel's, one packet holds.</param>
    internal RecordingAudioHandOff(int capacitySamples, int capacityBlocks, int largestPacketSamples)
    {
        _queue = new AudioBlockQueue(capacitySamples, capacityBlocks, ReservedForMarks);
        _block = new float[largestPacketSamples];
    }

    /// <summary>Makes the hand-off for the mixer's stereo cycles.</summary>
    /// <returns>The hand-off.</returns>
    internal static RecordingAudioHandOff Create() => new(IMixer.SampleRate * 2 * Channels, 1024, IMixer.MaximumCycleFrames * Channels);

    /// <summary>Queues one packet, copied; called only by the writer.</summary>
    /// <param name="planarSamples">The packet's channels, one after another, borrowed for this call.</param>
    /// <param name="frames">The frames per channel.</param>
    /// <param name="pts">Its timestamp, in milliseconds.</param>
    [AllocationFree]
    internal void Packet(ReadOnlySpan<float> planarSamples, int frames, long pts)
    {
        if (Volatile.Read(ref _stopWaiting) != 0)
        {
            Interlocked.Increment(ref _packetsRefused);
            return;
        }

        _ = _queue.TryWrite(planarSamples, frames, pts);
    }

    /// <summary>Queues the end of the mixer's silence; called only by the writer.</summary>
    /// <param name="pts">The end of the silence, in milliseconds.</param>
    [AllocationFree]
    internal void SilentThrough(long pts) => Mark(SilentThroughMark, pts, false);

    /// <summary>Queues the stream's start with its format; called only by the writer.</summary>
    /// <param name="channels">The channel count.</param>
    /// <param name="sampleRate">Samples per second.</param>
    internal void Started(int channels, int sampleRate) => Mark(StartedMark, ((long)channels << 32) | (uint)sampleRate, true);

    /// <summary>
    /// Queues the stream's stop; called only by the writer. With no room even in the reserve, nothing more is taken until
    /// the reader has handed over everything before it, then the stop.
    /// </summary>
    internal void Stopped()
    {
        if (Volatile.Read(ref _stopWaiting) != 0)
        {
            Interlocked.Increment(ref _marksRefused);
        }
        else if (!_queue.TryMark(StoppedMark, 0, true))
        {
            // Not dropped: handed over late, after what came before it.
            Interlocked.Increment(ref _stopsLate);
            Volatile.Write(ref _stopWaiting, 1);
        }
    }

    /// <summary>
    /// Hands everything queued to the receiver in order, then a stop that had no room, then what was dropped since the last
    /// time, packets and marks apart; called only by the reader.
    /// </summary>
    /// <param name="receiver">The recording's side.</param>
    internal void Drain(IRecordingAudioReceiver receiver)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        HandOver(receiver);
        if (Volatile.Read(ref _stopWaiting) != 0)
        {
            // Nothing is taken while the stop that had no room waits: what is queued came before it. The writer takes work
            // again only once the stop has been handed over.
            HandOver(receiver);
            receiver.Stopped();
            Volatile.Write(ref _stopWaiting, 0);
        }

        long packets = _queue.Dropped + Interlocked.Read(ref _packetsRefused);
        if (packets != _packetsReported)
        {
            _packetsReported = packets;
            receiver.Failed(string.Create(CultureInfo.InvariantCulture, $"{packets} browser audio packets were dropped because the recording's thread fell behind."));
        }

        long marks = _queue.DroppedMarks - Interlocked.Read(ref _stopsLate) + Interlocked.Read(ref _marksRefused);
        if (marks != _marksReported)
        {
            _marksReported = marks;
            receiver.Failed(string.Create(CultureInfo.InvariantCulture, $"{marks} browser audio stream marks (a start, a stop or an end of silence) were dropped because the recording's thread fell behind."));
        }
    }

    [AllocationFree]
    private void Mark(int mark, long stamp, bool mayUseReserve)
    {
        if (Volatile.Read(ref _stopWaiting) != 0)
        {
            Interlocked.Increment(ref _marksRefused);
            return;
        }

        _ = _queue.TryMark(mark, stamp, mayUseReserve);
    }

    private void HandOver(IRecordingAudioReceiver receiver)
    {
        while (_queue.TryRead(_block, out int mark, out int channels, out int frames, out long stamp))
        {
            switch (mark)
            {
                case StartedMark:
                    receiver.Started((int)(stamp >> 32), (int)(uint)stamp);
                    break;
                case StoppedMark:
                    receiver.Stopped();
                    break;
                case SilentThroughMark:
                    receiver.SilentThrough(stamp);
                    break;
                default:
                    receiver.Packet(_block.AsSpan(0, channels * frames), frames, stamp);
                    break;
            }
        }
    }
}
