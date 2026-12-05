// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;

namespace Denice.Desktop.Recording;

/// <summary>
/// A recording's audio track, shared by every recorder: copies the browser's mixed output into a bounded queue and submits
/// it to the recorder's <see cref="IAudioTrackInput"/>, with silence for every gap the <see cref="AudioWritePlanner"/>
/// plans, whenever the input accepts more. Not thread-safe: the owning recorder serializes every call.
/// </summary>
internal sealed class AudioTrack
{
    /// <summary>The channels every track carries: the mixer's stereo.</summary>
    internal const int Channels = 2;

    private const int MaximumSilenceBlocksPerDrain = 8;
    private static readonly float[] SilentSamples = new float[AudioWritePlanner.SilenceBlockFrames * Channels];
    private readonly AudioPacketQueue _pending = AudioPacketQueue.Create(96000);
    private readonly AudioWritePlanner _plan = AudioWritePlanner.Create(MaximumSilenceBlocksPerDrain);
    private readonly Func<long, bool> _videoReaches;
    private bool _ended;

    private AudioTrack(Func<long, bool> videoReaches)
    {
        _videoReaches = videoReaches;
    }

    /// <summary>Gets the sample position after everything submitted so far.</summary>
    internal long WrittenPosition => _plan.WrittenPosition;

    /// <summary>Gets the end of the audio the track holds: written samples or silence already committed.</summary>
    internal long CommittedPosition => Math.Max(_plan.WrittenPosition, _plan.SilenceTarget);

    /// <summary>Gets the packets waiting for the encoder input.</summary>
    internal int PendingPackets => _pending.Count;

    /// <summary>Creates the track over the registered encoder's audio input, with no video to keep up.</summary>
    /// <returns>The empty track.</returns>
    internal static AudioTrack Create() => new(_ => true);

    /// <summary>
    /// Creates the track over the registered encoder's audio input; before each write the video is brought up to the write's
    /// end (<paramref name="videoReaches"/>), and a write the video cannot reach yet waits, as for a busy input.
    /// </summary>
    /// <param name="videoReaches">Brings the video up to a sample position; false while it cannot.</param>
    /// <returns>The empty track.</returns>
    internal static AudioTrack Create(Func<long, bool> videoReaches) => new(videoReaches);

    /// <summary>
    /// Describes the track for the recording's drain trace without changing it: the queued packets and frames, the sample
    /// position the input accepted up to, the silence target and whether it is reached, the input's readiness, and whether
    /// the track ended.
    /// </summary>
    /// <returns>One line of figures.</returns>
    internal string DescribeState() =>
        string.Create(CultureInfo.InvariantCulture, $"audio queued={_pending.Count} packets/{_pending.Frames} frames, accepted to {_plan.WrittenPosition} samples ({(double)_plan.WrittenPosition / RecordingAudioTimeline.SampleRate:F3} s), silence target={_plan.SilenceTarget} complete={_plan.IsSilenceComplete}, ready={ServiceLookup.Get<IVideoEncoder>().Audio.IsReady}, ended={_ended}");

    /// <summary>
    /// Copies and queues one packet of the mixer's planar audio without its trimmed leading frames, then submits what the
    /// input accepts. A packet trimmed entirely queues nothing.
    /// </summary>
    /// <param name="planarSamples">The planar samples, channel by channel: channel c is the <paramref name="frames"/> samples
    /// from c × frames.</param>
    /// <param name="channels">The channel count.</param>
    /// <param name="frames">The frames per channel.</param>
    /// <param name="sampleRate">The sample rate.</param>
    /// <param name="placement">The packet's placement on the shared timeline.</param>
    /// <exception cref="IOException">The packet is not the mixer's 48 kHz stereo, or the queue is full.</exception>
    internal void Append(ReadOnlySpan<float> planarSamples, int channels, int frames, int sampleRate, RecordingAudioTimeline.Placement placement)
    {
        if (channels != Channels || sampleRate != RecordingAudioTimeline.SampleRate)
        {
            throw new IOException("Recording audio requires the configured 48 kHz stereo browser output.");
        }

        int trimmed = placement.TrimmedFrames;
        if (trimmed >= frames)
        {
            return;
        }

        float[] samples = PlanarAudio.Interleave(planarSamples, channels, frames);
        _pending.Enqueue(AudioPacket.Create(trimmed == 0 ? samples : samples[(trimmed * channels)..], frames - trimmed, placement.Position + trimmed));
        Drain();
    }

    /// <summary>Submits queued audio, then silence toward the silence target, while the input accepts it.</summary>
    internal void Drain()
    {
        _plan.BeginDrain();
        _pending.Drain(TryEncode);
        if (_pending.Count == 0)
        {
            FillSilence();
        }
    }

    /// <summary>Extends known inactive output with silence without allocating a gap-sized buffer.</summary>
    /// <param name="samplePosition">The end of the known silent interval.</param>
    internal void AdvanceSilenceTo(long samplePosition)
    {
        _plan.ExtendSilence(samplePosition);
        Drain();
    }

    /// <summary>Discards queued audio once the recording has ended.</summary>
    internal void Clear() => _pending.Clear();

    /// <summary>Submits everything queued and the silence up to the target, then ends the track.</summary>
    /// <exception cref="IOException">The input did not accept the rest within five seconds.</exception>
    internal void Finish()
    {
        if (_ended)
        {
            return;
        }

        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        long started = clock.GetTimestamp();
        while (_pending.Count > 0 || !_plan.IsSilenceComplete)
        {
            Drain();
            if (_pending.Count > 0 || !_plan.IsSilenceComplete)
            {
                if (clock.GetElapsedTime(started) > TimeSpan.FromSeconds(5))
                {
                    throw new IOException("The audio encoder did not drain within five seconds.");
                }

                Task.Delay(TimeSpan.FromMilliseconds(1), clock).GetAwaiter().GetResult();
            }
        }

        ServiceLookup.Get<IVideoEncoder>().Audio.End();
        _ended = true;
    }

    private bool TryEncode(AudioPacket packet)
    {
        while (true)
        {
            AudioWrite next = _plan.Next(packet.Position, packet.Frames);
            if (!TryWrite(next, packet))
            {
                return false;
            }

            if (next.Kind == AudioWriteKind.Packet)
            {
                return true;
            }
        }
    }

    private void FillSilence()
    {
        AudioWrite next = _plan.Next();
        while (TryWrite(next, packet: null))
        {
            next = _plan.Next();
        }
    }

    private bool TryWrite(AudioWrite next, AudioPacket? packet)
    {
        IAudioTrackInput input = ServiceLookup.Get<IVideoEncoder>().Audio;
        if (next.Kind == AudioWriteKind.None || !input.IsReady || !_videoReaches(next.Position + next.Frames))
        {
            return false;
        }

        input.Write(next.Kind == AudioWriteKind.Packet ? packet!.Samples : SilentSamples, next.Frames, next.Position);
        _plan.Written(next);
        return true;
    }
}
