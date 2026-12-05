// Copyright (c) Denice.ai. All rights reserved.

using Vortice.MediaFoundation;

namespace Denice.CrossPlatform.Windows.Hardware.Recording;

/// <summary>
/// One Media Foundation MP4 sink writer (the plain half of <see cref="ISinkWriter"/>): the writer, its byte stream, its DXGI
/// device manager and its tracked-sample capacity. Its holder keeps it in a field and releases it through
/// <see cref="ISinkWriter.Release"/>; only this assembly reads the native objects.
/// </summary>
internal sealed class SinkWriterState
{
    /// <summary>Initializes a new instance of the <see cref="SinkWriterState"/> class.</summary>
    /// <param name="writer">The owned sink writer.</param>
    /// <param name="stream">The owned byte stream, or null for a writer that opened its own file.</param>
    /// <param name="manager">The owned DXGI device manager, or null for an audio-only writer.</param>
    /// <param name="slots">The GPU video sample capacity, or null for an audio-only writer.</param>
    /// <param name="release">The tracked-sample allocator callback, or null for an audio-only writer.</param>
    internal SinkWriterState(IMFSinkWriter writer, IMFByteStream? stream, IMFDXGIDeviceManager? manager, SemaphoreSlim? slots, SampleRelease? release)
    {
        Writer = writer;
        Stream = stream;
        Manager = manager;
        Slots = slots;
        Release = release;
    }

    /// <summary>Gets the owned sink writer.</summary>
    internal IMFSinkWriter Writer { get; }

    /// <summary>Gets the owned byte stream, or null for a writer that opened its own file.</summary>
    internal IMFByteStream? Stream { get; }

    /// <summary>Gets the owned DXGI device manager, or null for an audio-only writer.</summary>
    internal IMFDXGIDeviceManager? Manager { get; }

    /// <summary>Gets the GPU video sample capacity, or null for an audio-only writer.</summary>
    internal SemaphoreSlim? Slots { get; }

    /// <summary>Gets the tracked-sample allocator callback, or null for an audio-only writer.</summary>
    internal SampleRelease? Release { get; }
}
