// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Hardware.Recording;

/// <summary>
/// The owned <see cref="IAudioInput"/> adapter: one retained AAC <c>AVAssetWriterInput</c>. It is <c>internal</c> with a
/// <c>private</c> constructor and handed out only as its interface, by the video writer it was added to.
/// </summary>
internal sealed class AudioInput : IAudioInput
{
    private readonly RetainedHandle _input;

    // Private constructor (Wall 1): only the writer that adds the input constructs it.
    private AudioInput(RetainedHandle input) => _input = input;

    /// <inheritdoc />
    public bool IsReady => VideoNative.BoolMessage(_input, VideoNative.Selector("isReadyForMoreMediaData")) != 0;

    /// <inheritdoc />
    public bool Append(nint sampleBuffer) => VideoNative.BoolArgument(_input, VideoNative.Selector("appendSampleBuffer:"), sampleBuffer) != 0;

    /// <inheritdoc />
    public void Finish() => _ = VideoNative.Send(_input, "markAsFinished");

    /// <inheritdoc />
    public void Dispose() => _input.Dispose();

    /// <summary>Takes ownership of an input the writer accepted.</summary>
    /// <param name="input">The retained input.</param>
    /// <returns>The input, as its interface.</returns>
    internal static IAudioInput Own(RetainedHandle input) => new AudioInput(input);
}
