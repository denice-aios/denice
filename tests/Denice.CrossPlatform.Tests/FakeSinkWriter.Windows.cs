// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// An MP4 sink writer with no encoder: it records the streams, samples and segment ends the recorder asks for, and returns
/// each video sample's capacity slot at once, or holds it while <see cref="RetainsSamples"/> is set until the test releases
/// it, as a slow encoder would. The recorder's <see cref="Dispose"/> only marks it released.
/// </summary>
internal sealed class FakeSinkWriter : ISinkWriter
{
    /// <summary>The video stream index the fake hands out.</summary>
    internal const int VideoStream = 0;

    /// <summary>The audio stream index the fake hands out.</summary>
    internal const int AudioStream = 1;

    /// <summary>Gets or sets the capacity semaphore the recorder handed over.</summary>
    internal SemaphoreSlim? Slots { get; set; }

    /// <summary>Gets or sets the destination the writer was created for.</summary>
    internal string? Path { get; set; }

    /// <summary>Gets or sets the encoder selection reported.</summary>
    internal EncoderSelection Selection { get; set; } = new(true, "fake-hardware-encoder");

    /// <summary>Gets or sets a value indicating whether video samples keep their slots until <see cref="ReleaseRetained"/>.</summary>
    internal bool RetainsSamples { get; set; }

    /// <summary>Gets or sets the failure adding the audio stream throws.</summary>
    internal Exception? AudioStreamFailure { get; set; }

    /// <summary>Gets or sets the failure an audio write throws.</summary>
    internal Exception? AudioFailure { get; set; }

    /// <summary>Gets the calls, by step name, in order.</summary>
    internal List<string> Calls { get; } = [];

    /// <summary>Gets the video stream's format.</summary>
    internal VideoStreamFormat? VideoFormat { get; private set; }

    /// <summary>Gets the audio stream's format.</summary>
    internal AudioStreamFormat? AudioFormat { get; private set; }

    /// <summary>Gets the stream the encoder was described for.</summary>
    internal int? DescribedStream { get; private set; }

    /// <summary>Gets the video samples written.</summary>
    internal List<VideoSample> Video { get; } = [];

    /// <summary>Gets the audio samples written.</summary>
    internal List<AudioSample> Audio { get; } = [];

    /// <summary>Gets the streams whose segment ended.</summary>
    internal List<int> EndedSegments { get; } = [];

    /// <summary>Gets a value indicating whether the file was finalized.</summary>
    internal bool Finalized { get; private set; }

    /// <summary>Gets a value indicating whether the writer was released.</summary>
    internal bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public int AddVideoStream(uint width, uint height, int framesPerSecond)
    {
        Calls.Add(nameof(AddVideoStream));
        VideoFormat = new VideoStreamFormat(width, height, framesPerSecond);
        return VideoStream;
    }

    /// <inheritdoc />
    public int AddAudioStream(int sampleRate, int channels)
    {
        Calls.Add(nameof(AddAudioStream));
        AudioFormat = new AudioStreamFormat(sampleRate, channels);
        return AudioStreamFailure is { } failure ? throw failure : AudioStream;
    }

    /// <inheritdoc />
    public void BeginWriting() => Calls.Add(nameof(BeginWriting));

    /// <inheritdoc />
    public EncoderSelection DescribeEncoder(int stream)
    {
        Calls.Add(nameof(DescribeEncoder));
        DescribedStream = stream;
        return Selection;
    }

    /// <inheritdoc />
    public void WriteVideo(int stream, IGpuTexture texture, long time, long duration)
    {
        Video.Add(new VideoSample(stream, texture, time, duration));
        if (!RetainsSamples)
        {
            Slots!.Release();
        }
    }

    /// <inheritdoc />
    public void WriteAudio(int stream, ReadOnlySpan<short> samples, long time, long duration)
    {
        if (AudioFailure is { } failure)
        {
            throw failure;
        }

        Audio.Add(new AudioSample(stream, samples.Length, time, duration));
    }

    /// <inheritdoc />
    public void EndSegment(int stream) => EndedSegments.Add(stream);

    /// <inheritdoc />
    public void FinalizeFile() => Finalized = true;

    /// <inheritdoc />
    public void Dispose() => IsDisposed = true;

    /// <summary>Releases retained video samples, as the encoder would once it has read them.</summary>
    /// <param name="count">The samples released.</param>
    internal void ReleaseRetained(int count) => Slots!.Release(count);

    /// <summary>The video stream's format.</summary>
    /// <param name="Width">The encoded width.</param>
    /// <param name="Height">The encoded height.</param>
    /// <param name="FramesPerSecond">The frame rate.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct VideoStreamFormat(uint Width, uint Height, int FramesPerSecond);

    /// <summary>The audio stream's format.</summary>
    /// <param name="SampleRate">The sample rate.</param>
    /// <param name="Channels">The channel count.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct AudioStreamFormat(int SampleRate, int Channels);

    /// <summary>One video sample.</summary>
    /// <param name="Stream">The stream index.</param>
    /// <param name="Texture">The NV12 texture.</param>
    /// <param name="Time">The sample time in 100 ns units.</param>
    /// <param name="Duration">The sample duration in 100 ns units.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct VideoSample(int Stream, IGpuTexture Texture, long Time, long Duration);

    /// <summary>One audio sample.</summary>
    /// <param name="Stream">The stream index.</param>
    /// <param name="Samples">The interleaved sample count.</param>
    /// <param name="Time">The sample time in 100 ns units.</param>
    /// <param name="Duration">The sample duration in 100 ns units.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct AudioSample(int Stream, int Samples, long Time, long Duration);
}
