// Copyright (c) Denice.ai. All rights reserved.

using Vortice.MediaFoundation;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>
/// One Media Foundation MP4 sink writer (the plain half of <see cref="ISinkWriter"/>): the writer, its byte stream, its DXGI
/// device manager, its NV12 slots and each slot's tracked-sample allocator callback. Its holder keeps it in a field and releases it through
/// <see cref="ISinkWriter.Release"/>; only this assembly reads the native objects.
/// </summary>
internal sealed class SinkWriterState
{
    /// <summary>Initializes a new instance of the <see cref="SinkWriterState"/> class.</summary>
    /// <param name="writer">The owned sink writer.</param>
    /// <param name="stream">The owned byte stream, or null for a writer that opened its own file.</param>
    /// <param name="manager">The owned DXGI device manager, or null for an audio-only writer.</param>
    /// <param name="slots">The NV12 slots' held samples, or null for an audio-only writer.</param>
    /// <param name="releases">Each slot's tracked-sample allocator callback, or null for an audio-only writer.</param>
    internal SinkWriterState(IMFSinkWriter writer, IMFByteStream? stream, IMFDXGIDeviceManager? manager, VideoSampleSlots? slots, SampleRelease[]? releases)
    {
        Writer = writer;
        Stream = stream;
        Manager = manager;
        Slots = slots;
        Releases = releases;
    }

    /// <summary>Gets the owned sink writer.</summary>
    internal IMFSinkWriter Writer { get; }

    /// <summary>Gets the owned byte stream, or null for a writer that opened its own file.</summary>
    internal IMFByteStream? Stream { get; }

    /// <summary>Gets the owned DXGI device manager, or null for an audio-only writer.</summary>
    internal IMFDXGIDeviceManager? Manager { get; }

    /// <summary>Gets the NV12 slots' held samples, or null for an audio-only writer.</summary>
    internal VideoSampleSlots? Slots { get; }

    /// <summary>Gets each slot's tracked-sample allocator callback, or null for an audio-only writer.</summary>
    internal IReadOnlyList<SampleRelease>? Releases { get; }
}
