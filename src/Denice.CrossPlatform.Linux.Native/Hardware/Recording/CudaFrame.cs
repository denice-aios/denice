// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// One owned device-only RGBA allocation, as GStreamer's CUDA memory wrapper sees it: where it is, and the ownership
/// hand-over the wrapper drives. The recorder's CUDA context derives its frames from it and owns every ownership decision;
/// the wrapper (<see cref="ICudaDriver.WrapFrame"/>) only calls these steps around the native transfer. It is plain
/// state, not a service: a recording holds many frames at once, and reuses each for a later copy.
/// </summary>
internal abstract class CudaFrame
{
    /// <summary>Initializes a new instance of the <see cref="CudaFrame"/> class.</summary>
    /// <param name="pointer">The device pointer.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    protected CudaFrame(ulong pointer, int width, int height)
    {
        Pointer = pointer;
        Width = width;
        Height = height;
    }

    /// <summary>Gets the borrowed GstCudaContext that owns the allocation.</summary>
    internal abstract nint Context { get; }

    /// <summary>Gets or sets the device pointer; zero once the allocation is freed.</summary>
    internal ulong Pointer { get; set; }

    /// <summary>Gets or sets the pixel width.</summary>
    internal int Width { get; set; }

    /// <summary>Gets or sets the pixel height.</summary>
    internal int Height { get; set; }

    /// <summary>Takes one native memory reference for a wrapper; a held frame may be wrapped again while it is retained.</summary>
    internal abstract void BeginNativeOwnership();

    /// <summary>Returns the reference when native wrapping fails before transfer.</summary>
    internal abstract void CancelNativeOwnership();

    /// <summary>Releases one native memory reference once that memory's final reference completes.</summary>
    internal abstract void ReleaseNativeOwnership();

    /// <summary>Records a failed native release while the allocation stays retained by its owner.</summary>
    /// <param name="error">The release failure.</param>
    internal abstract void RecordReleaseFailure(Exception error);
}
