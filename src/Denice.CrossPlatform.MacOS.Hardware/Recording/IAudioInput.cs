// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Hardware.Recording;

/// <summary>
/// The MP4 writer's real-time AAC input (an AVFoundation <c>AVAssetWriterInput</c>). The recording's audio track builds the
/// Core Media sample buffers; this is the only way it reaches AVFoundation.
/// </summary>
internal interface IAudioInput : IDisposable
{
    /// <summary>Gets a value indicating whether the input accepts another sample buffer now.</summary>
    bool IsReady { get; }

    /// <summary>Appends one Core Media sample buffer.</summary>
    /// <param name="sampleBuffer">The owned sample buffer, borrowed for the call.</param>
    /// <returns>Whether the input accepted it.</returns>
    bool Append(RetainedObject sampleBuffer);

    /// <summary>Marks the input finished after its last sample buffer.</summary>
    void Finish();
}
