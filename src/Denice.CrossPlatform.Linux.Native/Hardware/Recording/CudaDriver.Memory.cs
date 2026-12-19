// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The CUDA memory part of <see cref="CudaDriver"/>: transfers an owned device frame to GStreamer's public CUDA memory
/// allocator, whose final memory reference hands it back through a destroy notification.
/// </summary>
internal sealed partial class CudaDriver
{
    private static readonly DestroyNotify ReleaseCallback = ReleaseFrame;
    private static readonly nint ReleasePointer = Marshal.GetFunctionPointerForDelegate(ReleaseCallback);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DestroyNotify(nint userData);

    /// <inheritdoc />
    public nint WrapFrame(CudaFrame frame, nint videoInfo)
    {
        ArgumentNullException.ThrowIfNull(frame);
        frame.BeginNativeOwnership();
        GCHandle handle = GCHandle.Alloc(frame);
        nint memory = 0;
        try
        {
            memory = GstWrapCudaMemory(0, frame.Context, 0, videoInfo, frame.Pointer, GCHandle.ToIntPtr(handle), ReleasePointer);
        }
        finally
        {
            if (memory == 0)
            {
                handle.Free();
                frame.CancelNativeOwnership();
            }
        }

        return memory != 0 ? memory : throw new InvalidOperationException("GStreamer could not wrap the owned CUDA recording frame.");
    }

    private static void ReleaseFrame(nint userData)
    {
        GCHandle handle = GCHandle.FromIntPtr(userData);
        var frame = (CudaFrame)handle.Target!;
        try
        {
            frame.ReleaseNativeOwnership();
        }
        catch (InvalidOperationException error)
        {
            // A device release fails with InvalidOperationException (a CUDA status or a failed context push or pop, and
            // ObjectDisposedException derives from it). It cannot cross GDestroyNotify: the context keeps the frame
            // reachable and reports the failure to recording finalization.
            frame.RecordReleaseFailure(error);
        }
        finally
        {
            handle.Free();
        }
    }
}
