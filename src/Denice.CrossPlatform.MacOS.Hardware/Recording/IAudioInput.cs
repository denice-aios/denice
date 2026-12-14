// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Recording;

/// <summary>
/// The steps on the MP4 writer's real-time AAC input (an AVFoundation <c>AVAssetWriterInput</c>,
/// <see cref="AudioInputState"/>). The recording's audio track builds the Core Media sample buffers; this is the only way
/// it reaches AVFoundation.
/// </summary>
internal interface IAudioInput
{
    /// <summary>Gets a value indicating whether the input accepts another sample buffer now.</summary>
    /// <param name="input">The input.</param>
    /// <returns>Whether it is ready.</returns>
    bool IsReady(AudioInputState input);

    /// <summary>Appends one Core Media sample buffer.</summary>
    /// <param name="input">The input.</param>
    /// <param name="sampleBuffer">The owned sample buffer, borrowed for the call.</param>
    /// <returns>Whether the input accepted it.</returns>
    bool Append(AudioInputState input, RetainedObject sampleBuffer);

    /// <summary>Marks the input finished after its last sample buffer.</summary>
    /// <param name="input">The input.</param>
    void Finish(AudioInputState input);
}
