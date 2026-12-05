// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Desktop.Recording;
using FluentAssertions;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A video encoder with no encoder, for the shared recording pipeline on every OS: it records its start and each step the
/// pipeline asks for, scripts readiness, failures and a slow finalization, and its AAC input records every block. The test
/// that creates it disposes its events with <see cref="Release"/>; the pipeline's <see cref="Close"/> only counts.
/// </summary>
internal sealed class FakeVideoEncoder : IVideoEncoder
{
    /// <inheritdoc />
    public string Name => "fake-encoder";

    /// <inheritdoc />
    public IAudioTrackInput Audio => AacInput;

    /// <inheritdoc />
    public bool IsReadyForVideo
    {
        get
        {
            ReadinessChecks++;
            return Ready();
        }
    }

    /// <summary>Gets the AAC input.</summary>
    internal AudioInput AacInput { get; } = new();

    /// <summary>Gets or sets the readiness the encoder reports.</summary>
    internal Func<bool> Ready { get; set; } = () => true;

    /// <summary>Gets or sets whether a capture's GPU copy has finished; by default every copy finishes at once.</summary>
    internal Func<long, bool> CopyFinished { get; set; } = _ => true;

    /// <summary>Gets or sets the failure <see cref="ThrowIfFailed"/> reports.</summary>
    internal RecordingException? Failure { get; set; }

    /// <summary>Gets or sets the failure the next capture throws.</summary>
    internal RecordingException? CaptureFailure { get; set; }

    /// <summary>Gets or sets the failure ending the video throws.</summary>
    internal RecordingException? EndFailure { get; set; }

    /// <summary>Gets or sets the failure finalization throws.</summary>
    internal RecordingException? FinishFailure { get; set; }

    /// <summary>Gets or sets the result finalization returns.</summary>
    internal bool FinishResult { get; set; } = true;

    /// <summary>Gets or sets an event finalization waits for, as a slow native finalization does.</summary>
    internal ManualResetEventSlim? HoldFinish { get; set; }

    /// <summary>Gets an event set once finalization has started.</summary>
    internal ManualResetEventSlim FinishEntered { get; } = new();

    /// <summary>Gets an event set once the encoder is closed.</summary>
    internal ManualResetEventSlim Closed { get; } = new();

    /// <summary>Gets or sets the log the encoder's start and finalization are written to, in order with the run's other events.</summary>
    internal List<string> Events { get; set; } = [];

    /// <summary>Gets the size the encoder was last started at.</summary>
    internal SKSizeI StartedSize { get; private set; }

    /// <summary>Gets the steps, in order.</summary>
    internal List<string> Calls { get; } = [];

    /// <summary>Gets the newly captured frames, in order.</summary>
    internal List<long> Captured { get; } = [];

    /// <summary>Gets every frame submitted, handed-over captures and held copies, in order.</summary>
    internal List<long> Submitted { get; } = [];

    /// <summary>Gets the timestamp rate of the last submission.</summary>
    internal int LastFps { get; private set; }

    /// <summary>Gets the number of readiness checks.</summary>
    internal int ReadinessChecks { get; private set; }

    /// <summary>Gets the thread that finalized the recording.</summary>
    internal Thread? FinishThread { get; private set; }

    /// <summary>Gets a value indicating whether the finalization ran on a thread-pool thread, read on that thread.</summary>
    internal bool FinishedOnThePool { get; private set; }

    /// <summary>Gets the number of times the encoder was closed.</summary>
    internal int Closes { get; private set; }

    /// <inheritdoc />
    public void Start(string path, SKSizeI size)
    {
        Events.Add("encoder " + path);
        StartedSize = size;
    }

    /// <inheritdoc />
    public void ThrowIfFailed()
    {
        if (Failure is { } failure)
        {
            throw failure;
        }
    }

    /// <inheritdoc />
    public void Capture(long frameIndex)
    {
        if (CaptureFailure is { } failure)
        {
            throw failure;
        }

        Calls.Add("capture " + frameIndex);
        Captured.Add(frameIndex);
    }

    /// <inheritdoc />
    public bool IsCaptured(long frameIndex) => CopyFinished(frameIndex);

    /// <inheritdoc />
    public void Submit(long frameIndex, int fps)
    {
        CopyFinished(frameIndex).Should().BeTrue("a capture is handed over only once its GPU copy finished");
        Calls.Add("submit " + frameIndex);
        Submitted.Add(frameIndex);
        LastFps = fps;
    }

    /// <inheritdoc />
    public void SubmitHeld(long frameIndex, int fps)
    {
        Submitted.Should().NotBeEmpty("a copy repeats a frame already handed over");
        Calls.Add("held " + frameIndex);
        Submitted.Add(frameIndex);
        LastFps = fps;
    }

    /// <inheritdoc />
    public void EndVideo()
    {
        if (EndFailure is { } failure)
        {
            throw failure;
        }

        Calls.Add("end video");
    }

    /// <inheritdoc />
    public bool FinishWriting()
    {
        Events.Add("encoder finish");
        FinishThread = Thread.CurrentThread;
        FinishedOnThePool = Thread.CurrentThread.IsThreadPoolThread;
        FinishEntered.Set();
        HoldFinish?.Wait();
        if (FinishFailure is { } failure)
        {
            throw failure;
        }

        return FinishResult;
    }

    /// <inheritdoc />
    public void Cancel() => Calls.Add("cancel");

    /// <inheritdoc />
    public void Close()
    {
        Closes++;
        Closed.Set();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // The test owns the fake and releases its events with Release.
    }

    /// <summary>Disposes the encoder's events at the end of the test.</summary>
    internal void Release()
    {
        FinishEntered.Dispose();
        Closed.Dispose();
    }

    /// <summary>One block written to the track.</summary>
    /// <param name="Position">The first sample's position.</param>
    /// <param name="Frames">The stereo frames.</param>
    /// <param name="Silent">Whether every sample is zero.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct AudioBlock(long Position, int Frames, bool Silent);

    /// <summary>An AAC input with no encoder: it records every block written, scripts readiness, and records its end.</summary>
    internal sealed class AudioInput : IAudioTrackInput
    {
        /// <inheritdoc />
        public bool IsReady => Ready;

        internal bool Ready { get; set; } = true;

        internal List<AudioBlock> Writes { get; } = [];

        internal bool Ended { get; private set; }

        /// <inheritdoc />
        public void Write(float[] interleaved, int frames, long samplePosition) =>
            Writes.Add(new AudioBlock(samplePosition, frames, interleaved.AsSpan(0, frames * 2).IndexOfAnyExcept(0f) < 0));

        /// <inheritdoc />
        public void End() => Ended = true;
    }
}
