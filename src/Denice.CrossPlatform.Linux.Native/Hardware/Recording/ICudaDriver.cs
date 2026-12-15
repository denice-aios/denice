// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The CUDA driver's GL interop and GStreamer's CUDA context: the only way the recorder reaches CUDA. Each member is one
/// native step returning its CUDA status (zero is success) or native result; the recorder's CUDA context owns every
/// decision (device matching, the context stack, transfer bookkeeping, frame ownership, error wording), so that logic runs
/// against a fake on any machine. Only this assembly uses it: the recording reaches it through <see cref="ICudaCapture"/> and
/// <see cref="IGstRecorder"/>. The GStreamer calls need the packaged media runtime initialized first
/// (<see cref="IGstMedia"/>).
/// </summary>
internal interface ICudaDriver
{
    /// <summary>Initializes the driver (cuInit).</summary>
    /// <returns>The CUDA status.</returns>
    int Initialize();

    /// <summary>Identifies the CUDA devices of the current GL context (cuGLGetDevices, all devices, capacity one).</summary>
    /// <returns>The CUDA status, the device count and the first device.</returns>
    CudaGlDevices GetGlDevices();

    /// <summary>Loads GStreamer's CUDA driver binding (gst_cuda_load_library).</summary>
    /// <returns>Whether the host driver provides GStreamer's required API.</returns>
    bool LoadGstCuda();

    /// <summary>Pops this thread's current CUDA context.</summary>
    /// <returns>The popped CUcontext, or <see langword="null"/> when the pop failed.</returns>
    Handle? Pop();

    /// <summary>Registers a GL_TEXTURE_2D texture for read-only CUDA access.</summary>
    /// <param name="resource">The graphics resource, or <see langword="null"/> when registration failed.</param>
    /// <param name="texture">The texture name.</param>
    /// <returns>The CUDA status.</returns>
    int RegisterImage(out Handle? resource, uint texture);

    /// <summary>
    /// Maps a graphics resource on a stream (cuGraphicsMapResources). GL work issued before the call completes before any
    /// CUDA work issued on the stream after it begins.
    /// </summary>
    /// <param name="resource">The resource <see cref="RegisterImage"/> made.</param>
    /// <param name="stream">The stream <see cref="CreateStream"/> made, <see langword="null"/> for the default stream.</param>
    /// <returns>The CUDA status.</returns>
    int Map(Handle resource, Handle? stream);

    /// <summary>Reads a mapped resource's array (level and index zero).</summary>
    /// <param name="array">The array, or <see langword="null"/> when the call failed.</param>
    /// <param name="resource">The resource <see cref="RegisterImage"/> made, mapped.</param>
    /// <returns>The CUDA status.</returns>
    int MappedArray(out Handle? array, Handle resource);

    /// <summary>
    /// Unmaps a graphics resource on a stream (cuGraphicsUnmapResources). CUDA work issued on the stream before the call
    /// completes before any GL work issued after it begins.
    /// </summary>
    /// <param name="resource">The resource <see cref="RegisterImage"/> made, mapped.</param>
    /// <param name="stream">The stream <see cref="CreateStream"/> made, <see langword="null"/> for the default stream.</param>
    /// <returns>The CUDA status.</returns>
    int Unmap(Handle resource, Handle? stream);

    /// <summary>Copies device memory into a host buffer, waiting for the copy (cuMemcpyDtoH_v2, the buffer's length).</summary>
    /// <param name="host">The destination buffer.</param>
    /// <param name="device">The source device pointer.</param>
    /// <returns>The CUDA status.</returns>
    int CopyDeviceToHost(byte[] host, ulong device);

    /// <summary>Creates a stream that does not synchronize with the default stream (cuStreamCreate, CU_STREAM_NON_BLOCKING).</summary>
    /// <param name="stream">The stream, or <see langword="null"/> when creation failed.</param>
    /// <returns>The CUDA status.</returns>
    int CreateStream(out Handle? stream);

    /// <summary>Destroys a stream (cuStreamDestroy_v2).</summary>
    /// <param name="stream">The stream <see cref="CreateStream"/> made.</param>
    /// <returns>The CUDA status.</returns>
    int DestroyStream(Handle stream);

    /// <summary>Creates an event without timing (cuEventCreate, CU_EVENT_DISABLE_TIMING).</summary>
    /// <param name="cudaEvent">The event, or <see langword="null"/> when creation failed.</param>
    /// <returns>The CUDA status.</returns>
    int CreateEvent(out Handle? cudaEvent);

    /// <summary>Records an event after the work queued on a stream so far (cuEventRecord).</summary>
    /// <param name="cudaEvent">The event <see cref="CreateEvent"/> made.</param>
    /// <param name="stream">The stream <see cref="CreateStream"/> made.</param>
    /// <returns>The CUDA status.</returns>
    int RecordEvent(Handle cudaEvent, Handle stream);

    /// <summary>Asks, without waiting, whether an event's work is done (cuEventQuery).</summary>
    /// <param name="cudaEvent">The event <see cref="CreateEvent"/> made.</param>
    /// <returns>Zero when done, CUDA_ERROR_NOT_READY (600) while pending, or another CUDA status.</returns>
    int QueryEvent(Handle cudaEvent);

    /// <summary>Destroys an event (cuEventDestroy_v2).</summary>
    /// <param name="cudaEvent">The event <see cref="CreateEvent"/> made.</param>
    /// <returns>The CUDA status.</returns>
    int DestroyEvent(Handle cudaEvent);

    /// <summary>Unregisters a graphics resource.</summary>
    /// <param name="resource">The resource <see cref="RegisterImage"/> made.</param>
    /// <returns>The CUDA status.</returns>
    int Unregister(Handle resource);

    /// <summary>Frees device memory.</summary>
    /// <param name="device">The device pointer.</param>
    /// <returns>The CUDA status.</returns>
    int Free(ulong device);

    /// <summary>Waits for the current context's work (cuCtxSynchronize).</summary>
    /// <returns>The CUDA status.</returns>
    int Synchronize();

    /// <summary>Creates a GstCudaContext on a device.</summary>
    /// <param name="device">The device.</param>
    /// <returns>The owned context, or zero.</returns>
    nint NewContext(uint device);

    /// <summary>Pushes a GstCudaContext onto this thread's context stack.</summary>
    /// <param name="context">The context.</param>
    /// <returns>Whether the push succeeded.</returns>
    bool Push(nint context);

    /// <summary>Reads a GstCudaContext's CUcontext.</summary>
    /// <param name="context">The context.</param>
    /// <returns>The CUcontext, equal to what <see cref="Pop"/> returns for it.</returns>
    Handle Handle(nint context);

    /// <summary>Releases a GstCudaContext reference.</summary>
    /// <param name="context">The context.</param>
    void Release(nint context);

    /// <summary>Creates a gst.cuda.context GstContext carrying a GstCudaContext, for an element to share.</summary>
    /// <param name="context">The GstCudaContext.</param>
    /// <returns>The owned GstContext, or zero.</returns>
    nint NewContextMessage(nint context);

    /// <summary>
    /// Wraps a device frame as GStreamer CUDA memory described by a video info. On success the frame belongs to GStreamer
    /// until the memory's final reference releases it (<see cref="CudaFrame.ReleaseNativeOwnership"/>); on failure its
    /// native ownership is cancelled and this throws.
    /// </summary>
    /// <param name="frame">The device frame.</param>
    /// <param name="videoInfo">The frame's GstVideoInfo.</param>
    /// <returns>The owned GstMemory.</returns>
    nint WrapFrame(CudaFrame frame, nint videoInfo);

    /// <summary>Allocates device memory.</summary>
    /// <param name="device">The device pointer.</param>
    /// <param name="bytes">The size.</param>
    /// <returns>The CUDA status.</returns>
    int Allocate(out ulong device, nuint bytes);

    /// <summary>Copies a mapped array into tightly pitched device memory.</summary>
    /// <param name="array">The source array <see cref="MappedArray"/> read.</param>
    /// <param name="device">The destination device pointer.</param>
    /// <param name="pitch">The row pitch and copied row width in bytes.</param>
    /// <param name="height">The row count.</param>
    /// <returns>The CUDA status.</returns>
    int CopyArrayToDevice(Handle array, ulong device, nuint pitch, nuint height);

    /// <summary>Queues a copy of a mapped array into tightly pitched device memory on a stream (cuMemcpy2DAsync_v2).</summary>
    /// <param name="array">The source array <see cref="MappedArray"/> read.</param>
    /// <param name="device">The destination device pointer.</param>
    /// <param name="pitch">The row pitch and copied row width in bytes.</param>
    /// <param name="height">The row count.</param>
    /// <param name="stream">The stream <see cref="CreateStream"/> made.</param>
    /// <returns>The CUDA status.</returns>
    int CopyArrayToDeviceAsync(Handle array, ulong device, nuint pitch, nuint height, Handle stream);
}
