// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The input of an AudioConverter created through <see cref="IAudioToolbox.CreateConverter"/>: the converter's input
/// procedure, on the render thread.
/// </summary>
public interface IAudioConverterSource
{
    /// <summary>Provides the next input frames as non-interleaved stereo.</summary>
    /// <param name="requested">The frames the converter asks for.</param>
    /// <param name="input">Receives the buffers holding the frames.</param>
    /// <returns>The frames provided, at most <paramref name="requested"/>.</returns>
    [AllocationFree]
    int Provide(int requested, out RenderBufferList input);
}
