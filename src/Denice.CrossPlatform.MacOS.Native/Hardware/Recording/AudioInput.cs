// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Recording;

/// <summary>
/// The owned <see cref="IAudioInput"/> adapter: the messages to a retained AAC <c>AVAssetWriterInput</c>
/// (<see cref="AudioInputState"/>). It is <c>internal</c>, made only in its assembly's <c>Registration.Register</c> and
/// handed out only as its interface.
/// </summary>
internal sealed class AudioInput : IAudioInput
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AudioInput"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal AudioInput()
    {
    }

    /// <inheritdoc />
    public bool IsReady(AudioInputState input)
    {
        ArgumentNullException.ThrowIfNull(input);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        return runtime.SendBool(input.Input, runtime.Selector("isReadyForMoreMediaData"));
    }

    /// <inheritdoc />
    public bool Append(AudioInputState input, RetainedObject sampleBuffer)
    {
        ArgumentNullException.ThrowIfNull(input);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        return runtime.SendBool(input.Input, runtime.Selector("appendSampleBuffer:"), sampleBuffer);
    }

    /// <inheritdoc />
    public void Finish(AudioInputState input)
    {
        ArgumentNullException.ThrowIfNull(input);
        _ = ServiceLookup.Get<IObjectiveCRuntime>().Call(input.Input, "markAsFinished");
    }
}
