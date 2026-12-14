// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Recording;

/// <summary>
/// The MP4 writer's real-time AAC input, as plain state: one retained AVFoundation <c>AVAssetWriterInput</c>, which
/// <see cref="IAudioInput"/> drives. Disposing releases it.
/// </summary>
internal sealed class AudioInputState : IDisposable
{
    /// <summary>Initializes a new instance of the <see cref="AudioInputState"/> class.</summary>
    /// <param name="input">The retained input the writer accepted.</param>
    internal AudioInputState(RetainedObject input) => Input = input;

    /// <summary>Gets the retained input.</summary>
    internal RetainedObject Input { get; }

    /// <inheritdoc />
    public void Dispose() => Input.Dispose();
}
