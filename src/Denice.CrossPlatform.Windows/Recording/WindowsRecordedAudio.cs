// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Recording;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// Copies the browser's sole output stream into the MP4's AAC track (production-audio-core): 48 kHz stereo planar float
/// packets become interleaved 16-bit PCM, the Media Foundation AAC encoder's input, written at the positions the shared
/// <see cref="RecordingAudioTimeline"/> places them, with the shared <see cref="AudioWritePlanner"/>'s silence filling the
/// gaps. The sink writer queues every write (it applies its own backpressure), so each planned write is performed at once.
/// Pure: the native write is the given callback. Not thread-safe: the owning recorder serializes every call.
/// </summary>
internal sealed class WindowsRecordedAudio
{
    /// <summary>The track's channel count.</summary>
    internal const int Channels = 2;

    private const int MaximumSilenceBlocksPerDrain = 8;
    private static readonly short[] SilentSamples = new short[AudioWritePlanner.SilenceBlockFrames * Channels];
    private readonly Action<short[], int, long> _write;
    private readonly AudioWritePlanner _plan = AudioWritePlanner.Create(MaximumSilenceBlocksPerDrain);

    private WindowsRecordedAudio(Action<short[], int, long> write) => _write = write;

    /// <summary>Gets the sample position after everything written so far.</summary>
    internal long WrittenPosition => _plan.WrittenPosition;

    /// <summary>Creates the track writer.</summary>
    /// <param name="write">Writes interleaved 16-bit stereo samples: the samples, their frame count and their first sample position.</param>
    /// <returns>The empty track.</returns>
    internal static WindowsRecordedAudio Create(Action<short[], int, long> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        return new(write);
    }

    /// <summary>Converts one float sample to 16-bit PCM, clamping to full scale.</summary>
    /// <param name="sample">The float sample, nominally in [-1, 1].</param>
    /// <returns>The 16-bit sample.</returns>
    internal static short ToPcm16(float sample) => (short)Math.Round(Math.Clamp(sample, -1f, 1f) * short.MaxValue);

    /// <summary>Interleaves planar float channels into 16-bit stereo PCM.</summary>
    /// <param name="planes">One pointer per channel.</param>
    /// <param name="frames">The samples per channel.</param>
    /// <returns>The interleaved samples.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Recording audio: the mixer hands planar float channels as borrowed native pointers.")]
    internal static unsafe short[] Interleave(nint planes, int frames)
    {
        var interleaved = new short[checked(frames * Channels)];
        for (int channel = 0; channel < Channels; channel++)
        {
            float* source = ((float**)planes)[channel];
            for (int frame = 0; frame < frames; frame++)
            {
                interleaved[(frame * Channels) + channel] = ToPcm16(source[frame]);
            }
        }

        return interleaved;
    }

    /// <summary>Writes one packet at its timeline position, after any silence before it.</summary>
    /// <param name="planes">The array of planar float channel pointers.</param>
    /// <param name="channels">The channel count.</param>
    /// <param name="frames">The samples per channel.</param>
    /// <param name="sampleRate">The samples per second.</param>
    /// <param name="samplePosition">The packet's first sample position.</param>
    /// <exception cref="IOException">The packet is not 48 kHz stereo, or overlaps samples already written.</exception>
    internal void Append(nint planes, int channels, int frames, int sampleRate, long samplePosition)
    {
        if (channels != Channels || sampleRate != RecordingAudioTimeline.SampleRate)
        {
            throw new IOException("Recording audio requires the configured 48 kHz stereo browser output.");
        }

        short[] samples = Interleave(planes, frames);
        _plan.BeginDrain();
        while (true)
        {
            AudioWrite next = _plan.Next(samplePosition, frames);
            if (next.Kind == AudioWriteKind.None)
            {
                // This drain's silence budget is spent; the next drain continues toward the packet.
                _plan.BeginDrain();
                continue;
            }

            Perform(next, next.Kind == AudioWriteKind.Packet ? samples : SilentSamples);
            if (next.Kind == AudioWriteKind.Packet)
            {
                return;
            }
        }
    }

    /// <summary>Extends known inactive output with silence, a bounded number of blocks per call.</summary>
    /// <param name="samplePosition">The end of the known silent interval.</param>
    internal void AdvanceSilenceTo(long samplePosition)
    {
        _plan.ExtendSilence(samplePosition);
        FillSilence();
    }

    /// <summary>Writes the remaining silence up to the last extended target before the track ends.</summary>
    internal void Finish()
    {
        while (!_plan.IsSilenceComplete)
        {
            FillSilence();
        }
    }

    private void FillSilence()
    {
        _plan.BeginDrain();
        for (AudioWrite next = _plan.Next(); next.Kind == AudioWriteKind.Silence; next = _plan.Next())
        {
            Perform(next, SilentSamples);
        }
    }

    private void Perform(AudioWrite write, short[] samples)
    {
        _write(samples, write.Frames, write.Position);
        _plan.Written(write);
    }
}
