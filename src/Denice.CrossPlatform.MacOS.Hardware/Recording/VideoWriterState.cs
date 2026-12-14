// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;

namespace Denice.CrossPlatform.MacOS.Native.Hardware.Recording;

/// <summary>
/// One AVFoundation MP4 writer, as plain state: the retained writer, its real-time H.264 input, the pixel-buffer adaptor,
/// the pool's allocation settings and the fixed video size. <see cref="IVideoWriter"/> opens it and does every native step
/// on it; the recorder keeps it. Disposing releases every retained object.
/// </summary>
internal sealed class VideoWriterState : IDisposable
{
    /// <summary>Initializes a new instance of the <see cref="VideoWriterState"/> class, before its native objects exist.</summary>
    /// <param name="width">The fixed video width.</param>
    /// <param name="height">The fixed video height.</param>
    internal VideoWriterState(int width, int height)
    {
        Width = width;
        Height = height;
    }

    /// <summary>Gets the fixed video width.</summary>
    internal int Width { get; }

    /// <summary>Gets the fixed video height.</summary>
    internal int Height { get; }

    /// <summary>Gets or sets the retained <c>AVAssetWriter</c>.</summary>
    internal RetainedObject? Writer { get; set; }

    /// <summary>Gets or sets the retained real-time H.264 input.</summary>
    internal RetainedObject? Video { get; set; }

    /// <summary>Gets or sets the retained pixel-buffer adaptor.</summary>
    internal RetainedObject? Adaptor { get; set; }

    /// <summary>Gets or sets the retained pool allocation settings (the allocation threshold).</summary>
    internal RetainedObject? AllocationSettings { get; set; }

    /// <inheritdoc />
    public void Dispose()
    {
        AllocationSettings?.Dispose();
        Adaptor?.Dispose();
        Video?.Dispose();
        Writer?.Dispose();
        AllocationSettings = null;
        Adaptor = null;
        Video = null;
        Writer = null;
    }
}
