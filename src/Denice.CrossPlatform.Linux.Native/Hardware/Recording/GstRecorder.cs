// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The <see cref="IGstRecorder"/> task over the recording's GStreamer graph (<see cref="GstRecordingGraph"/>) and the
/// packaged media runtime (<see cref="IGstMedia"/>). It makes no native call of its own. Made only in
/// <see cref="Registration.Register"/>.
/// </summary>
internal sealed class GstRecorder : IGstRecorder
{
    /// <summary>Initializes a new instance of the <see cref="GstRecorder"/> class; made only in <see cref="Registration.Register"/>.</summary>
    internal GstRecorder()
    {
    }

    /// <inheritdoc />
    public Handle Create(Handle capture, string path, GstRecordingFormat format, Func<string, SafeFileHandle> createFile) =>
        new GstRecording(GstRecordingGraph.Create(OwnHandles.Value<CudaRecordingContext, LinuxCudaContext>(capture), path, format, createFile));

    /// <inheritdoc />
    public string EncoderName(Handle recording) => Graph(recording).HardwareEncoder;

    /// <inheritdoc />
    public ulong QueuedVideoFrames(Handle recording) => Graph(recording).QueuedFrames;

    /// <inheritdoc />
    public ulong QueuedAudioBuffers(Handle recording) => ServiceLookup.Get<IGstMedia>().QueuedBuffers(Graph(recording).AudioSource);

    /// <inheritdoc />
    public void WriteVideo(Handle recording, Handle frame, ulong timestamp, ulong duration) =>
        Graph(recording).Push(OwnHandles.Value<CudaRecordingFrame, LinuxCudaContext.DeviceFrame>(frame), timestamp, duration);

    /// <inheritdoc />
    public int WriteAudio(Handle recording, ReadOnlySpan<float> interleaved, ulong timestamp, ulong duration) =>
        ServiceLookup.Get<IGstMedia>().PushSamples(Graph(recording).AudioSource, interleaved, timestamp, duration);

    /// <inheritdoc />
    public void EndVideo(Handle recording) => Graph(recording).EndVideo();

    /// <inheritdoc />
    public int EndAudio(Handle recording) => ServiceLookup.Get<IGstMedia>().EndStream(Graph(recording).AudioSource);

    /// <inheritdoc />
    public void ThrowIfFailed(Handle recording) => Graph(recording).CheckErrors();

    /// <inheritdoc />
    public void WaitForEnd(Handle recording) => Graph(recording).WaitForEnd();

    /// <inheritdoc />
    public void StopPipeline(Handle recording) => Graph(recording).StopPipeline();

    /// <inheritdoc />
    public void Release(Handle recording) => Graph(recording).Release();

    private static GstRecordingGraph Graph(Handle recording) => OwnHandles.Value<GstRecording, GstRecordingGraph>(recording);
}
