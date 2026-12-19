// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;
using Denice.CrossPlatform.MacOS.Native.Hardware.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// An H.264 writer with no encoder: it records what the recorder asks of it and lets a test script readiness, pool
/// backpressure, failures and a slow finalization. The writer and its AAC input are states over empty handles, so a
/// test sees whether the recorder released them. The test that creates it disposes its events with
/// <see cref="Release"/>.
/// </summary>
internal sealed class FakeVideoWriter : IVideoWriter
{
    private readonly Queue<int> _poolStatuses = new();
    private RetainedObject? _writer;
    private RetainedObject? _audio;

    internal bool Writing { get; set; } = true;

    internal Func<bool> ReadyForVideo { get; set; } = () => true;

    internal bool AcceptsInput { get; set; } = true;

    internal bool StartResult { get; set; } = true;

    internal bool AppendResult { get; set; } = true;

    internal bool FinishResult { get; set; } = true;

    internal ManualResetEventSlim? HoldFinish { get; set; }

    internal ManualResetEventSlim FinishEntered { get; } = new();

    internal List<long> Appended { get; } = [];

    internal List<FakePixelBuffer> Buffers { get; } = [];

    /// <summary>Gets the destination and size the writer was opened with, null before it was.</summary>
    internal OpenedWriter? Opened { get; private set; }

    /// <summary>Gets the AAC input the writer added, null before it added one.</summary>
    internal AudioInputState? AudioInput { get; private set; }

    /// <summary>Gets a value indicating whether the recorder released the writer it opened.</summary>
    internal bool WriterReleased => _writer is { IsClosed: true };

    /// <summary>Gets a value indicating whether the recorder released the AAC input the writer added.</summary>
    internal bool AudioReleased => _audio is { IsClosed: true };

    internal int InputsAdded { get; private set; }

    internal int? StartedFps { get; private set; }

    internal bool VideoFinished { get; private set; }

    internal bool Cancelled { get; private set; }

    /// <summary>Gets the pixel buffer references still held.</summary>
    internal int LiveReferences => Buffers.Sum(buffer => buffer.References);

    public VideoWriterState Open(string destination, int width, int height)
    {
        Opened = new OpenedWriter(destination, width, height);
        _writer = Empty();
        return new VideoWriterState(width, height) { Writer = _writer };
    }

    public bool IsWriting(VideoWriterState writer) => Writing;

    public bool IsReadyForVideo(VideoWriterState writer) => ReadyForVideo();

    public string ErrorDescription(VideoWriterState writer) => "fake encoder error (FakeDomain 7). details";

    public AudioInputState AddAudioInput(VideoWriterState writer, int sampleRate, int channels, int bitRate)
    {
        InputsAdded++;
        if (!AcceptsInput)
        {
            throw new IOException("The MP4 writer cannot accept AAC audio.");
        }

        _audio = Empty();
        AudioInput = new AudioInputState(_audio);
        return AudioInput;
    }

    public bool Start(VideoWriterState writer, int fps)
    {
        StartedFps = fps;
        return StartResult;
    }

    public int TryCreatePixelBuffer(VideoWriterState writer, out PixelBufferState? buffer)
    {
        int status = _poolStatuses.Count > 0 ? _poolStatuses.Dequeue() : 0;
        if (status != 0)
        {
            buffer = null;
            return status;
        }

        var created = FakePixelBuffer.Create(Buffers.Count + 1);
        Buffers.Add(created);
        buffer = created.Reference();
        return 0;
    }

    public bool Append(VideoWriterState writer, PixelBufferState buffer, long frameIndex, int fps)
    {
        // AVAssetWriterInputPixelBufferAdaptor raises NSInternalInconsistencyException, which ends the process.
        if (!ReadyForVideo())
        {
            throw new InvalidOperationException("A pixel buffer cannot be appended when readyForMoreMediaData is NO.");
        }

        Appended.Add(frameIndex);
        return AppendResult;
    }

    public void FinishVideo(VideoWriterState writer) => VideoFinished = true;

    public bool FinishWriting(VideoWriterState writer)
    {
        FinishEntered.Set();
        HoldFinish?.Wait();
        return FinishResult;
    }

    public void CancelWriting(VideoWriterState writer) => Cancelled = true;

    /// <summary>Queues the status of the next pool allocations.</summary>
    /// <param name="statuses">The Core Video statuses, in order.</param>
    internal void QueuePoolStatuses(params int[] statuses)
    {
        foreach (int status in statuses)
        {
            _poolStatuses.Enqueue(status);
        }
    }

    /// <summary>Disposes the writer's events at the end of the test.</summary>
    internal void Release() => FinishEntered.Dispose();

    private static RetainedObject Empty() => RetainedObject.Own(0, RetainedObject.Release.ObjectiveC);

    /// <summary>The destination and size a writer was opened with.</summary>
    /// <param name="Path">The destination.</param>
    /// <param name="Width">The video width.</param>
    /// <param name="Height">The video height.</param>
    internal sealed record OpenedWriter(string Path, int Width, int Height);
}
