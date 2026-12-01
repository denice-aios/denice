// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// An H.264 writer with no encoder: it records what the recorder asks of it and lets a test script readiness, pool
/// backpressure, failures and a slow finalization. The test that creates it disposes its events with
/// <see cref="Release"/>; the recorder's <see cref="Dispose"/> only marks the writer released.
/// </summary>
internal sealed class FakeVideoWriter : IVideoWriter
{
    private readonly Queue<int> _poolStatuses = new();

    /// <inheritdoc />
    public bool IsWriting => Writing;

    /// <inheritdoc />
    public bool IsReadyForVideo => ReadyForVideo();

    /// <inheritdoc />
    public string ErrorDescription => "fake encoder error (FakeDomain 7). details";

    internal bool Writing { get; set; } = true;

    internal Func<bool> ReadyForVideo { get; set; } = () => true;

    internal bool AcceptsInput { get; set; } = true;

    internal bool StartResult { get; set; } = true;

    internal bool AppendResult { get; set; } = true;

    internal bool FinishResult { get; set; } = true;

    internal ManualResetEventSlim? HoldFinish { get; set; }

    internal ManualResetEventSlim FinishEntered { get; } = new();

    internal ManualResetEventSlim Disposed { get; } = new();

    internal List<long> Appended { get; } = [];

    internal List<FakePixelBuffer> Buffers { get; } = [];

    internal int InputsAdded { get; private set; }

    internal int? StartedFps { get; private set; }

    internal bool VideoFinished { get; private set; }

    internal bool Cancelled { get; private set; }

    /// <summary>Gets the pixel buffer references still held.</summary>
    internal int LiveReferences => Buffers.Sum(buffer => buffer.References);

    /// <inheritdoc />
    public IAudioInput AddAudioInput(int sampleRate, int channels, int bitRate)
    {
        InputsAdded++;
        return AcceptsInput ? new WriterAudioInput() : throw new IOException("The MP4 writer cannot accept AAC audio.");
    }

    /// <inheritdoc />
    public bool Start(int fps)
    {
        StartedFps = fps;
        return StartResult;
    }

    /// <inheritdoc />
    public int TryCreatePixelBuffer(out IPixelBuffer? buffer)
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

    /// <inheritdoc />
    public bool Append(IPixelBuffer buffer, long frameIndex, int fps)
    {
        Appended.Add(frameIndex);
        return AppendResult;
    }

    /// <inheritdoc />
    public void FinishVideo() => VideoFinished = true;

    /// <inheritdoc />
    public bool FinishWriting()
    {
        FinishEntered.Set();
        HoldFinish?.Wait();
        return FinishResult;
    }

    /// <inheritdoc />
    public void CancelWriting() => Cancelled = true;

    /// <inheritdoc />
    public void Dispose() => Disposed.Set();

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
    internal void Release()
    {
        FinishEntered.Dispose();
        Disposed.Dispose();
    }

    private sealed class WriterAudioInput : IAudioInput
    {
        public bool IsReady => true;

        public bool Append(RetainedObject sampleBuffer) => true;

        public void Finish()
        {
        }

        public void Dispose()
        {
        }
    }
}
