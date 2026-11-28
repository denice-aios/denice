// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.CrossPlatform.Recording;

namespace Denice.CrossPlatform.Linux.Recording;

/// <summary>
/// The Linux recording's audio track input: the branch's appsrc, whose buffers carry the planned blocks at their sample
/// positions on the recording timeline. It accepts another block while fewer than <see cref="MaximumQueuedBuffers"/> wait.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "GStreamer copies the pinned block into its own buffer before the call returns.")]
internal sealed class GstAudioInput : IAudioTrackInput
{
    /// <summary>The most blocks queued in the appsrc before the track waits.</summary>
    internal const ulong MaximumQueuedBuffers = 32;

    private readonly nint _source;

    private GstAudioInput(nint source) => _source = source;

    /// <inheritdoc />
    public bool IsReady => GstPipelineNative.QueuedBuffers(_source) < MaximumQueuedBuffers;

    /// <inheritdoc />
    public unsafe void Write(float[] interleaved, int frames, long samplePosition)
    {
        ArgumentNullException.ThrowIfNull(interleaved);
        nuint bytes = checked((nuint)frames * AudioTrack.Channels * sizeof(float));
        nint buffer = GstPipelineNative.NewAllocatedBuffer(0, bytes, 0);
        if (buffer == 0)
        {
            throw new IOException("GStreamer could not allocate a recording audio buffer.");
        }

        try
        {
            fixed (float* samples = interleaved)
            {
                if (GstPipelineNative.FillBuffer(buffer, 0, (nint)samples, bytes) != bytes)
                {
                    throw new IOException("GStreamer could not fill a recording audio buffer.");
                }
            }

            GstPipelineNative.SetTiming(buffer, RecordingAudioBranch.Nanoseconds(samplePosition), RecordingAudioBranch.Duration(samplePosition, frames));
        }
        catch
        {
            GstNative.UnrefMiniObject(buffer);
            throw;
        }

        // gst_app_src_push_buffer takes the buffer whatever it returns.
        int flow = GstPipelineNative.PushBuffer(_source, buffer);
        if (flow != 0)
        {
            throw new IOException(string.Create(CultureInfo.InvariantCulture, $"GStreamer could not queue recorded audio; flow status {flow}."));
        }
    }

    /// <inheritdoc />
    public void End()
    {
        int flow = GstPipelineNative.EndStream(_source);
        if (flow != 0)
        {
            throw new IOException(string.Create(CultureInfo.InvariantCulture, $"GStreamer could not end the recorded audio stream; flow status {flow}."));
        }
    }

    /// <summary>Configures the branch's appsrc as the mixer's live 48 kHz stereo float input.</summary>
    /// <param name="source">The audio appsrc, owned by its pipeline.</param>
    /// <returns>The input.</returns>
    internal static GstAudioInput Create(nint source)
    {
        nint caps = GstNative.CapsFromString(RecordingAudioBranch.Caps);
        if (caps == 0)
        {
            throw new InvalidOperationException("GStreamer could not parse the recording audio caps.");
        }

        try
        {
            // The track bounds the queue itself (IsReady), so the appsrc holds whatever it is given.
            GstPipelineNative.ConfigureLiveSource(source, caps, 0);
        }
        finally
        {
            GstNative.UnrefMiniObject(caps);
        }

        return new GstAudioInput(source);
    }
}
