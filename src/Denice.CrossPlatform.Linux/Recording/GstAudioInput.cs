// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;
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

    private readonly nint _source;

    /// <summary>Initializes a new instance of the <see cref="GstAudioInput"/> class; made only by the
    /// <see cref="AudioInputMaker"/> registered in <see cref="Registration.Register"/>.</summary>
    /// <param name="source">The audio appsrc, configured by <see cref="Configure"/>.</param>
    internal GstAudioInput(nint source)
    {
        _source = source;
    }

    /// <inheritdoc />
    public bool IsReady => QueuedBuffers < MaximumQueuedBuffers;

    /// <summary>Gets the available GStreamer appsrc queue's current buffer count.</summary>
    internal ulong QueuedBuffers => ServiceLookup.Get<IGstMedia>().QueuedBuffers(_source);

    /// <inheritdoc />
    public void Write(float[] interleaved, int frames, long samplePosition)
    {
        ArgumentNullException.ThrowIfNull(interleaved);
        nuint bytes = checked((nuint)frames * IAudioTrackInput.Channels * sizeof(float));
        int flow = ServiceLookup.Get<IGstMedia>().PushSamples(_source, interleaved, bytes, RecordingAudioBranch.Nanoseconds(samplePosition), RecordingAudioBranch.Duration(samplePosition, frames));
        if (flow != 0)
        {
            throw new RecordingException(string.Create(CultureInfo.InvariantCulture, $"GStreamer could not queue recorded audio; flow status {flow}."));
        }
    }

    /// <inheritdoc />
    public void Complete()
    {
        int flow = ServiceLookup.Get<IGstMedia>().EndStream(_source);
        if (flow != 0)
        {
            throw new RecordingException(string.Create(CultureInfo.InvariantCulture, $"GStreamer could not end the recorded audio stream; flow status {flow}."));
        }
    }

    /// <summary>Configures the audio branch's appsrc for the track's caps.</summary>
    /// <param name="source">The audio appsrc.</param>
    /// <returns>The configured appsrc.</returns>
    internal static nint Configure(nint source)
    {
        // The track bounds the queue itself (IsReady), so the appsrc holds whatever it is given.
        if (!ServiceLookup.Get<IGstMedia>().ConfigureLiveSource(source, RecordingAudioBranch.Caps, 0))
        {
            throw new InvalidOperationException("GStreamer could not parse the recording audio caps.");
        }

        return source;
    }
}
