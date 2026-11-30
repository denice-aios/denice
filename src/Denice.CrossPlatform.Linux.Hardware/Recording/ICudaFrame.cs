// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Hardware.Recording;

/// <summary>
/// One owned device-only RGBA allocation, as GStreamer's CUDA memory wrapper sees it: where it is, and the ownership
/// hand-over the wrapper drives. The recorder's CUDA context implements it and owns every ownership decision; the
/// wrapper (<see cref="ICudaDriver.WrapFrame"/>) only calls these steps around the native transfer.
/// </summary>
internal interface ICudaFrame
{
    /// <summary>Gets the borrowed GstCudaContext that owns the allocation.</summary>
    nint Context { get; }

    /// <summary>Gets the device pointer.</summary>
    ulong Pointer { get; }

    /// <summary>Gets the pixel width.</summary>
    int Width { get; }

    /// <summary>Gets the pixel height.</summary>
    int Height { get; }

    /// <summary>Reserves the allocation for exactly one native memory wrapper.</summary>
    void BeginNativeOwnership();

    /// <summary>Returns ownership when native wrapping fails before transfer.</summary>
    void CancelNativeOwnership();

    /// <summary>Releases the allocation after its final native memory reference completes.</summary>
    void ReleaseNativeOwnership();

    /// <summary>Records a failed native release while the allocation stays retained by its owner.</summary>
    /// <param name="error">The release failure.</param>
    void RecordReleaseFailure(Exception error);
}
