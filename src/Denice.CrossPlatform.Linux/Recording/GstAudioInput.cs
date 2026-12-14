// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Linux.Recording;

/// <summary>
/// The recording's audio track input: the graph's audio appsrc, fed timestamped interleaved float32 buffers. It keeps the
/// queue bound, the timestamps and the error wording, and reaches the graph only through <see cref="IGstRecorder"/>.
/// </summary>
internal sealed class GstAudioInput : IAudioTrackInput
{
    /// <summary>The appsrc queue depth the track keeps below.</summary>
    internal const ulong MaximumQueuedBuffers = 32;

    private readonly Handle _recording;

    /// <summary>Initializes a new instance of the <see cref="GstAudioInput"/> class; made only by the
    /// <see cref="AudioInputMaker"/> registered in <see cref="Registration.Register"/>.</summary>
    /// <param name="recording">The recording whose audio input this feeds.</param>
    internal GstAudioInput(Handle recording)
    {
        _recording = recording;
    }

    /// <inheritdoc />
    public bool IsReady => QueuedBuffers < MaximumQueuedBuffers;

    /// <summary>Gets the available GStreamer appsrc queue's current buffer count.</summary>
    internal ulong QueuedBuffers => ServiceLookup.Get<IGstRecorder>().QueuedAudioBuffers(_recording);

    /// <inheritdoc />
    public void Write(float[] interleaved, int frames, long samplePosition)
    {
        ArgumentNullException.ThrowIfNull(interleaved);
        int samples = checked(frames * IAudioTrackInput.Channels);
        int flow = ServiceLookup.Get<IGstRecorder>().WriteAudio(_recording, interleaved.AsSpan(0, samples), RecordingAudioBranch.Nanoseconds(samplePosition), RecordingAudioBranch.Duration(samplePosition, frames));
        if (flow != 0)
        {
            throw new RecordingException(string.Create(CultureInfo.InvariantCulture, $"GStreamer could not queue recorded audio; flow status {flow}."));
        }
    }

    /// <inheritdoc />
    public void Complete()
    {
        int flow = ServiceLookup.Get<IGstRecorder>().EndAudio(_recording);
        if (flow != 0)
        {
            throw new RecordingException(string.Create(CultureInfo.InvariantCulture, $"GStreamer could not end the recorded audio stream; flow status {flow}."));
        }
    }
}
