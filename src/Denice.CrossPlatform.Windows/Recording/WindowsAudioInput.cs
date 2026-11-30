// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Recording;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// The MP4's AAC track input on Windows (production-audio-core): the shared <see cref="AudioTrack"/> copies the browser's
/// sole output stream into it. Each planned block reaches the Media Foundation AAC encoder as interleaved 16-bit PCM, the
/// encoder's input format (the sink writer's converters are disabled). The sink writer queues every write and applies its
/// own backpressure, so the input is always ready. Pure: the native write and end are the given callbacks.
/// </summary>
internal sealed class WindowsAudioInput : IAudioTrackInput
{
    private readonly Action<short[], int, long> _write;
    private readonly Action _end;
    private short[] _pcm = [];

    private WindowsAudioInput(Action<short[], int, long> write, Action end)
    {
        _write = write;
        _end = end;
    }

    /// <inheritdoc />
    public bool IsReady => true;

    /// <inheritdoc />
    public void Write(float[] interleaved, int frames, long samplePosition)
    {
        ArgumentNullException.ThrowIfNull(interleaved);
        int count = checked(frames * AudioTrack.Channels);
        if (_pcm.Length < count)
        {
            _pcm = new short[count];
        }

        for (int sample = 0; sample < count; sample++)
        {
            _pcm[sample] = ToPcm16(interleaved[sample]);
        }

        // The native write copies the samples before it returns, so the conversion buffer is reused.
        _write(_pcm, frames, samplePosition);
    }

    /// <inheritdoc />
    public void End() => _end();

    /// <summary>Creates the input over its native write and end.</summary>
    /// <param name="write">Writes interleaved 16-bit stereo samples: the samples, their frame count and their first sample position.</param>
    /// <param name="end">Ends the encoder's audio stream after its last block.</param>
    /// <returns>The input.</returns>
    internal static WindowsAudioInput Create(Action<short[], int, long> write, Action end)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(end);
        return new(write, end);
    }

    /// <summary>Converts one float sample to 16-bit PCM, clamping to full scale.</summary>
    /// <param name="sample">The float sample, nominally in [-1, 1].</param>
    /// <returns>The 16-bit sample.</returns>
    internal static short ToPcm16(float sample) => (short)Math.Round(Math.Clamp(sample, -1f, 1f) * short.MaxValue);
}
