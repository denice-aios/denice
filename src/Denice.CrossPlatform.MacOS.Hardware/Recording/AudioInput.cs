// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Hardware.Recording;

/// <summary>
/// The owned <see cref="IAudioInput"/> adapter: one retained AAC <c>AVAssetWriterInput</c>. It is <c>internal</c> with a
/// <c>private</c> constructor and handed out only as its interface, by the video writer it was added to.
/// </summary>
internal sealed class AudioInput : IAudioInput
{
    private static readonly IObjectiveCRuntime Runtime = ObjectiveCRuntime.Shared;
    private readonly RetainedObject _input;

    // Private constructor (Wall 1): only the writer that adds the input constructs it.
    private AudioInput(RetainedObject input) => _input = input;

    /// <inheritdoc />
    public bool IsReady => Runtime.SendBool(_input, Runtime.Selector("isReadyForMoreMediaData"));

    /// <inheritdoc />
    public bool Append(RetainedObject sampleBuffer) => Runtime.SendBool(_input, Runtime.Selector("appendSampleBuffer:"), sampleBuffer);

    /// <inheritdoc />
    public void Finish() => _ = Runtime.Call(_input, "markAsFinished");

    /// <inheritdoc />
    public void Dispose() => _input.Dispose();

    /// <summary>Takes ownership of an input the writer accepted.</summary>
    /// <param name="input">The retained input.</param>
    /// <returns>The input, as its interface.</returns>
    internal static IAudioInput Own(RetainedObject input) => new AudioInput(input);
}
