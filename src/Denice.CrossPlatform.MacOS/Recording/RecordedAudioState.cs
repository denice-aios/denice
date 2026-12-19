// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;
using Denice.CrossPlatform.MacOS.Native.Hardware.Recording;

namespace Denice.CrossPlatform.MacOS.Recording;

/// <summary>
/// The MP4's AAC track, as plain state: the writer's AAC input and the PCM format description its sample buffers carry.
/// <see cref="RecordedAudio"/> opens it and writes through it; the encoder keeps it and disposes it with its writer.
/// </summary>
internal sealed class RecordedAudioState : IDisposable
{
    private RetainedObject? _description;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="RecordedAudioState"/> class.</summary>
    /// <param name="input">The writer's AAC input.</param>
    /// <param name="description">The PCM format description.</param>
    internal RecordedAudioState(AudioInputState input, RetainedObject description)
    {
        Input = input;
        _description = description;
    }

    /// <summary>Gets the writer's AAC input.</summary>
    internal AudioInputState Input { get; }

    /// <summary>Gets the PCM format description, or null once disposed.</summary>
    internal RetainedObject? Description => _description;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _description?.Dispose();
        _description = null;
        Input.Dispose();
    }
}
