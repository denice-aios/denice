// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Hardware.Recording;

/// <summary>
/// The CUDA driver's GL interop and GStreamer's CUDA context: the only way the recorder reaches CUDA. Each member is one
/// native step returning its CUDA status (zero is success) or native result; the recorder's CUDA context owns every
/// decision (device matching, the context stack, transfer bookkeeping, frame ownership, error wording), so that logic runs
/// against a fake on any machine. The GStreamer calls need the packaged media runtime initialized first
/// (<see cref="IGstMedia"/>).
/// </summary>
internal interface ICudaDriver
{
    /// <summary>Initializes the driver (cuInit).</summary>
    /// <returns>The CUDA status.</returns>
    int Initialize();

    /// <summary>Identifies the CUDA device of the current GL context (cuGLGetDevices, all devices, capacity one).</summary>
    /// <param name="count">The number of devices found.</param>
    /// <param name="device">The first device.</param>
    /// <returns>The CUDA status.</returns>
    int GetGlDevice(out uint count, out int device);

    /// <summary>Loads GStreamer's CUDA driver binding (gst_cuda_load_library).</summary>
    /// <returns>Whether the host driver provides GStreamer's required API.</returns>
    bool LoadGstCuda();

    /// <summary>Creates a GstCudaContext on a device.</summary>
    /// <param name="device">The device.</param>
    /// <returns>The owned context, or zero.</returns>
    nint NewContext(uint device);

    /// <summary>Pushes a GstCudaContext onto this thread's context stack.</summary>
    /// <param name="context">The context.</param>
    /// <returns>Whether the push succeeded.</returns>
    bool Push(nint context);

    /// <summary>Pops this thread's current CUDA context.</summary>
    /// <param name="popped">The popped CUcontext.</param>
    /// <returns>Whether the pop succeeded.</returns>
    bool Pop(out nint popped);

    /// <summary>Reads a GstCudaContext's CUcontext.</summary>
    /// <param name="context">The context.</param>
    /// <returns>The CUcontext.</returns>
    nint Handle(nint context);

    /// <summary>Releases a GstCudaContext reference.</summary>
    /// <param name="context">The context.</param>
    void Release(nint context);

    /// <summary>Registers a GL_TEXTURE_2D texture for read-only CUDA access.</summary>
    /// <param name="resource">The graphics resource.</param>
    /// <param name="texture">The texture name.</param>
    /// <returns>The CUDA status.</returns>
    int RegisterImage(out nint resource, uint texture);

    /// <summary>Maps a graphics resource.</summary>
    /// <param name="resource">The resource.</param>
    /// <returns>The CUDA status.</returns>
    int Map(nint resource);

    /// <summary>Reads a mapped resource's array (level and index zero).</summary>
    /// <param name="array">The array.</param>
    /// <param name="resource">The resource.</param>
    /// <returns>The CUDA status.</returns>
    int MappedArray(out nint array, nint resource);

    /// <summary>Allocates device memory.</summary>
    /// <param name="device">The device pointer.</param>
    /// <param name="bytes">The size.</param>
    /// <returns>The CUDA status.</returns>
    int Allocate(out ulong device, nuint bytes);

    /// <summary>Copies a mapped array into tightly pitched device memory.</summary>
    /// <param name="array">The source array.</param>
    /// <param name="device">The destination device pointer.</param>
    /// <param name="pitch">The row pitch and copied row width in bytes.</param>
    /// <param name="height">The row count.</param>
    /// <returns>The CUDA status.</returns>
    int CopyArrayToDevice(nint array, ulong device, nuint pitch, nuint height);

    /// <summary>Unmaps a graphics resource.</summary>
    /// <param name="resource">The resource.</param>
    /// <returns>The CUDA status.</returns>
    int Unmap(nint resource);

    /// <summary>Unregisters a graphics resource.</summary>
    /// <param name="resource">The resource.</param>
    /// <returns>The CUDA status.</returns>
    int Unregister(nint resource);

    /// <summary>Frees device memory.</summary>
    /// <param name="device">The device pointer.</param>
    /// <returns>The CUDA status.</returns>
    int Free(ulong device);

    /// <summary>Waits for the current context's work (cuCtxSynchronize).</summary>
    /// <returns>The CUDA status.</returns>
    int Synchronize();
}
