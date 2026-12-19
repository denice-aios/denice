// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The <see cref="IGstRecorder"/> task over the recording's GStreamer graph (<see cref="GstRecordingGraph"/>), which it
/// hands out as an <see cref="IGstRecording"/> its caller owns, and the packaged media runtime (<see cref="IGstMedia"/>).
/// It makes no native call of its own. Made only in <see cref="Registration.Register"/>.
/// </summary>
internal sealed class GstRecorder : IGstRecorder
{
    /// <summary>Initializes a new instance of the <see cref="GstRecorder"/> class; made only in <see cref="Registration.Register"/>.</summary>
    internal GstRecorder()
    {
    }

    /// <inheritdoc />
    public IGstRecording Create(ICudaRecordingContext capture, string path, GstRecordingFormat format, Func<string, SafeFileHandle> createFile) =>
        GstRecordingGraph.Create(MadeHere.As<LinuxCudaContext>(capture, nameof(capture)), path, format, createFile);

    /// <inheritdoc />
    public void WriteVideo(IGstRecording recording, Handle frame, ulong timestamp, ulong duration) =>
        Graph(recording).Push(OwnHandles.Value<CudaRecordingFrame, LinuxCudaContext.DeviceFrame>(frame), timestamp, duration);

    /// <inheritdoc />
    public int WriteAudio(IGstRecording recording, ReadOnlySpan<float> interleaved, ulong timestamp, ulong duration) =>
        ServiceLookup.Get<IGstMedia>().PushSamples(Graph(recording).AudioSource, interleaved, timestamp, duration);

    /// <inheritdoc />
    public void EndVideo(IGstRecording recording) => Graph(recording).EndVideo();

    /// <inheritdoc />
    public int EndAudio(IGstRecording recording) => ServiceLookup.Get<IGstMedia>().EndStream(Graph(recording).AudioSource);

    /// <inheritdoc />
    public void ThrowIfFailed(IGstRecording recording) => Graph(recording).CheckErrors();

    /// <inheritdoc />
    public void WaitForEnd(IGstRecording recording) => Graph(recording).WaitForEnd();

    /// <inheritdoc />
    public void StopPipeline(IGstRecording recording) => Graph(recording).StopPipeline();

    private static GstRecordingGraph Graph(IGstRecording recording) => MadeHere.As<GstRecordingGraph>(recording, nameof(recording));
}
