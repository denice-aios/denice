// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.CrossPlatform.Linux.Hardware.Recording;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Linux.Recording;

/// <summary>
/// The recording's audio track input: the audio branch's appsrc, fed timestamped interleaved float32 buffers. It keeps the
/// queue bound, the timestamps and the error wording, and reaches the appsrc only through <see cref="IGstMedia"/>.
/// </summary>
internal sealed class GstAudioInput : IAudioTrackInput
{
    /// <summary>The appsrc queue depth the track keeps below.</summary>
    internal const ulong MaximumQueuedBuffers = 32;

    private readonly IGstMedia _media;
    private readonly nint _source;

    private GstAudioInput(IGstMedia media, nint source)
    {
        _media = media;
        _source = source;
    }

    /// <inheritdoc />
    public bool IsReady => _media.QueuedBuffers(_source) < MaximumQueuedBuffers;

    /// <inheritdoc />
    public void Write(float[] interleaved, int frames, long samplePosition)
    {
        ArgumentNullException.ThrowIfNull(interleaved);
        nuint bytes = checked((nuint)frames * AudioTrack.Channels * sizeof(float));
        int flow = _media.PushSamples(_source, interleaved, bytes, RecordingAudioBranch.Nanoseconds(samplePosition), RecordingAudioBranch.Duration(samplePosition, frames));
        if (flow != 0)
        {
            throw new RecordingException(string.Create(CultureInfo.InvariantCulture, $"GStreamer could not queue recorded audio; flow status {flow}."));
        }
    }

    /// <inheritdoc />
    public void End()
    {
        int flow = _media.EndStream(_source);
        if (flow != 0)
        {
            throw new RecordingException(string.Create(CultureInfo.InvariantCulture, $"GStreamer could not end the recorded audio stream; flow status {flow}."));
        }
    }

    /// <summary>Configures the audio branch's appsrc and creates the input on it.</summary>
    /// <param name="media">The packaged media runtime.</param>
    /// <param name="source">The audio appsrc.</param>
    /// <returns>The input.</returns>
    internal static GstAudioInput Create(IGstMedia media, nint source)
    {
        ArgumentNullException.ThrowIfNull(media);

        // The track bounds the queue itself (IsReady), so the appsrc holds whatever it is given.
        if (!media.ConfigureLiveSource(source, RecordingAudioBranch.Caps, 0))
        {
            throw new InvalidOperationException("GStreamer could not parse the recording audio caps.");
        }

        return new GstAudioInput(media, source);
    }
}
