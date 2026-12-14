// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// The libcuda and libgstcuda imports, private members of their owner (the native owner table: both libraries belong to
/// ICudaDriver), and the public CUDA_MEMCPY2D layout they take.
/// </summary>
internal sealed partial class CudaDriver
{
    /// <summary>Initializes GStreamer's CUDA driver dispatch table.</summary>
    /// <returns>Whether the host driver exports the required API.</returns>
    [LibraryImport("libgstcuda-1.0.so.0", EntryPoint = "gst_cuda_load_library")]
    private static partial int GstLoadCudaDriver();

    /// <summary>Invokes gst_cuda_context_new.</summary>
    /// <param name="device">The native device argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstcuda-1.0.so.0", EntryPoint = "gst_cuda_context_new")]
    private static partial nint GstNewCudaContext(uint device);

    /// <summary>Invokes gst_cuda_context_push.</summary>
    /// <param name="context">The native context argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstcuda-1.0.so.0", EntryPoint = "gst_cuda_context_push")]
    private static partial int GstPushCudaContext(nint context);

    /// <summary>Invokes gst_cuda_context_pop.</summary>
    /// <param name="context">The native context argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstcuda-1.0.so.0", EntryPoint = "gst_cuda_context_pop")]
    private static partial int GstPopCudaContext(out nint context);

    /// <summary>Gets the native CUDA context owned by GStreamer.</summary>
    /// <param name="context">The GstCudaContext.</param>
    /// <returns>The borrowed CUDA context.</returns>
    [LibraryImport("libgstcuda-1.0.so.0", EntryPoint = "gst_cuda_context_get_handle")]
    private static partial nint GstGetCudaContextHandle(nint context);

    /// <summary>Invokes gst_cuda_allocator_alloc_wrapped.</summary>
    /// <param name="allocator">The native allocator argument.</param>
    /// <param name="context">The native context argument.</param>
    /// <param name="stream">The native stream argument.</param>
    /// <param name="info">The native info argument.</param>
    /// <param name="pointer">The native pointer argument.</param>
    /// <param name="userData">The native userData argument.</param>
    /// <param name="notify">The native notify argument.</param>
    /// <returns>The native result.</returns>
    [LibraryImport("libgstcuda-1.0.so.0", EntryPoint = "gst_cuda_allocator_alloc_wrapped")]
    private static partial nint GstWrapCudaMemory(nint allocator, nint context, nint stream, nint info, ulong pointer, nint userData, nint notify);

    /// <summary>Creates a context message carrying the exact CUDA context.</summary>
    /// <param name="context">The borrowed GstCudaContext.</param>
    /// <returns>The owned GstContext.</returns>
    [LibraryImport("libgstcuda-1.0.so.0", EntryPoint = "gst_context_new_cuda_context")]
    private static partial nint GstNewCudaContextMessage(nint context);

    /// <summary>Invokes cuInit.</summary>
    /// <param name="flags">The native flags argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuInit")]
    private static partial int CudaInitialize(uint flags);

    /// <summary>Invokes cuGLGetDevices.</summary>
    /// <param name="count">The native count argument.</param>
    /// <param name="device">The native device argument.</param>
    /// <param name="capacity">The native capacity argument.</param>
    /// <param name="deviceList">The native deviceList argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuGLGetDevices")]
    private static partial int CudaGetGlDevices(out uint count, out int device, uint capacity, uint deviceList);

    /// <summary>Invokes cuGraphicsGLRegisterImage.</summary>
    /// <param name="resource">The native resource argument.</param>
    /// <param name="texture">The native texture argument.</param>
    /// <param name="target">The native target argument.</param>
    /// <param name="flags">The native flags argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuGraphicsGLRegisterImage")]
    private static partial int CudaRegisterImage(out nint resource, uint texture, uint target, uint flags);

    /// <summary>Invokes cuGraphicsMapResources.</summary>
    /// <param name="count">The native count argument.</param>
    /// <param name="resource">The native resource argument.</param>
    /// <param name="stream">The native stream argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuGraphicsMapResources")]
    private static partial int CudaMapResources(uint count, in nint resource, nint stream);

    /// <summary>Invokes cuGraphicsSubResourceGetMappedArray.</summary>
    /// <param name="array">The native array argument.</param>
    /// <param name="resource">The native resource argument.</param>
    /// <param name="arrayIndex">The native arrayIndex argument.</param>
    /// <param name="mipLevel">The native mipLevel argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuGraphicsSubResourceGetMappedArray")]
    private static partial int CudaGetMappedArray(out nint array, nint resource, uint arrayIndex, uint mipLevel);

    /// <summary>Invokes cuMemcpy2DUnaligned_v2.</summary>
    /// <param name="copy">The native copy argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuMemcpy2DUnaligned_v2")]
    private static partial int CudaCopy(in CudaCopy2D copy);

    /// <summary>Invokes cuMemcpy2DAsync_v2.</summary>
    /// <param name="copy">The native copy argument.</param>
    /// <param name="stream">The native stream argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuMemcpy2DAsync_v2")]
    private static partial int CudaCopyAsync(in CudaCopy2D copy, nint stream);

    /// <summary>Invokes cuMemcpyDtoH_v2.</summary>
    /// <param name="host">The native destination argument.</param>
    /// <param name="device">The native source argument.</param>
    /// <param name="bytes">The native byte count argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuMemcpyDtoH_v2")]
    private static partial int CudaCopyDeviceToHost([Out] byte[] host, ulong device, nuint bytes);

    /// <summary>Invokes cuStreamCreate.</summary>
    /// <param name="stream">The native stream argument.</param>
    /// <param name="flags">The native flags argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuStreamCreate")]
    private static partial int CudaCreateStream(out nint stream, uint flags);

    /// <summary>Invokes cuStreamDestroy_v2.</summary>
    /// <param name="stream">The native stream argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuStreamDestroy_v2")]
    private static partial int CudaDestroyStream(nint stream);

    /// <summary>Invokes cuEventCreate.</summary>
    /// <param name="cudaEvent">The native event argument.</param>
    /// <param name="flags">The native flags argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuEventCreate")]
    private static partial int CudaCreateEvent(out nint cudaEvent, uint flags);

    /// <summary>Invokes cuEventRecord.</summary>
    /// <param name="cudaEvent">The native event argument.</param>
    /// <param name="stream">The native stream argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuEventRecord")]
    private static partial int CudaRecordEvent(nint cudaEvent, nint stream);

    /// <summary>Invokes cuEventQuery.</summary>
    /// <param name="cudaEvent">The native event argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuEventQuery")]
    private static partial int CudaQueryEvent(nint cudaEvent);

    /// <summary>Invokes cuEventDestroy_v2.</summary>
    /// <param name="cudaEvent">The native event argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuEventDestroy_v2")]
    private static partial int CudaDestroyEvent(nint cudaEvent);

    /// <summary>Invokes cuGraphicsUnmapResources.</summary>
    /// <param name="count">The native count argument.</param>
    /// <param name="resource">The native resource argument.</param>
    /// <param name="stream">The native stream argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuGraphicsUnmapResources")]
    private static partial int CudaUnmapResources(uint count, in nint resource, nint stream);

    /// <summary>Invokes cuGraphicsUnregisterResource.</summary>
    /// <param name="resource">The native resource argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuGraphicsUnregisterResource")]
    private static partial int CudaUnregisterResource(nint resource);

    /// <summary>Invokes cuMemAlloc_v2.</summary>
    /// <param name="pointer">The native pointer argument.</param>
    /// <param name="bytes">The native bytes argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuMemAlloc_v2")]
    private static partial int CudaAllocate(out ulong pointer, nuint bytes);

    /// <summary>Invokes cuMemFree_v2.</summary>
    /// <param name="pointer">The native pointer argument.</param>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuMemFree_v2")]
    private static partial int CudaFree(ulong pointer);

    /// <summary>Invokes cuCtxSynchronize.</summary>
    /// <returns>The CUDA status code.</returns>
    [LibraryImport("libcuda.so.1", EntryPoint = "cuCtxSynchronize")]
    private static partial int CudaSynchronize();

    /// <summary>Matches the public CUDA_MEMCPY2D ABI on the supported 64-bit Linux targets.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct CudaCopy2D
    {
        /// <summary>The native SourceX field.</summary>
        internal nuint SourceX;

        /// <summary>The native SourceY field.</summary>
        internal nuint SourceY;

        /// <summary>The native SourceType field.</summary>
        internal int SourceType;

        /// <summary>The native SourceHost field.</summary>
        internal nint SourceHost;

        /// <summary>The native SourceDevice field.</summary>
        internal ulong SourceDevice;

        /// <summary>The native SourceArray field.</summary>
        internal nint SourceArray;

        /// <summary>The native SourcePitch field.</summary>
        internal nuint SourcePitch;

        /// <summary>The native DestinationX field.</summary>
        internal nuint DestinationX;

        /// <summary>The native DestinationY field.</summary>
        internal nuint DestinationY;

        /// <summary>The native DestinationType field.</summary>
        internal int DestinationType;

        /// <summary>The native DestinationHost field.</summary>
        internal nint DestinationHost;

        /// <summary>The native DestinationDevice field.</summary>
        internal ulong DestinationDevice;

        /// <summary>The native DestinationArray field.</summary>
        internal nint DestinationArray;

        /// <summary>The native DestinationPitch field.</summary>
        internal nuint DestinationPitch;

        /// <summary>The native WidthBytes field.</summary>
        internal nuint WidthBytes;

        /// <summary>The native Height field.</summary>
        internal nuint Height;
    }
}
