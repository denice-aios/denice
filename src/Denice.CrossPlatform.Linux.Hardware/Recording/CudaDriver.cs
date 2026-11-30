// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.CompilerServices;

namespace Denice.CrossPlatform.Linux.Hardware.Recording;

/// <summary>
/// The owned <see cref="ICudaDriver"/> adapter and the native owner of libcuda (graphics interop) and libgstcuda (the
/// GStreamer CUDA context and memory wrapper). Each member is one native call. A GstCudaContext is a GStreamer object, so
/// its reference is released through the GStreamer owner. It is <c>internal</c> with a <c>private</c> constructor and
/// handed out only as its interface.
/// </summary>
internal sealed partial class CudaDriver : ICudaDriver
{
    private const uint Texture2D = 0x0DE1;
    private const uint ReadOnlyRegistration = 1;
    private readonly IGstMedia _media;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private CudaDriver(IGstMedia media)
    {
        _media = media;
    }

    /// <inheritdoc />
    public int Initialize() => CudaInitialize(0);

    /// <inheritdoc />
    public CudaGlDevices GetGlDevices() => new(CudaGetGlDevices(out uint count, out int device, 1, 1), count, device);

    /// <inheritdoc />
    public bool LoadGstCuda() => GstLoadCudaDriver() != 0;

    /// <inheritdoc />
    public nint NewContext(uint device) => GstNewCudaContext(device <= int.MaxValue ? device : throw new ArgumentOutOfRangeException(nameof(device), device, "CUDA device ordinals are non-negative ints."));

    /// <inheritdoc />
    public bool Push(nint context) => GstPushCudaContext(Required(context)) != 0;

    /// <inheritdoc />
    public nint Pop() => GstPopCudaContext(out nint popped) != 0 ? popped : 0;

    /// <inheritdoc />
    public nint Handle(nint context) => GstGetCudaContextHandle(Required(context));

    /// <inheritdoc />
    public void Release(nint context) => _media.Release(context);

    /// <inheritdoc />
    public nint NewContextMessage(nint context) => GstNewCudaContextMessage(Required(context));

    /// <inheritdoc />
    public int RegisterImage(out nint resource, uint texture) => CudaRegisterImage(out resource, texture, Texture2D, ReadOnlyRegistration);

    /// <inheritdoc />
    public int Map(nint resource) => CudaMapResources(1, Required(resource), 0);

    /// <inheritdoc />
    public int MappedArray(out nint array, nint resource) => CudaGetMappedArray(out array, Required(resource), 0, 0);

    /// <inheritdoc />
    public int Allocate(out ulong device, nuint bytes) => CudaAllocate(out device, bytes != 0 ? bytes : throw new ArgumentOutOfRangeException(nameof(bytes), bytes, "An allocation needs at least one byte."));

    /// <inheritdoc />
    public int CopyArrayToDevice(nint array, ulong device, nuint pitch, nuint height)
    {
        var copy = new CudaCopy2D
        {
            SourceType = 3,
            SourceArray = array,
            DestinationType = 2,
            DestinationDevice = device,
            DestinationPitch = pitch,
            WidthBytes = pitch,
            Height = height,
        };
        return CudaCopy(in copy);
    }

    /// <inheritdoc />
    public int Unmap(nint resource) => CudaUnmapResources(1, Required(resource), 0);

    /// <inheritdoc />
    public int Unregister(nint resource) => CudaUnregisterResource(Required(resource));

    /// <inheritdoc />
    public int Free(ulong device) => CudaFree(device != 0 ? device : throw new ArgumentException("A device pointer is required.", nameof(device)));

    /// <inheritdoc />
    public int Synchronize() => CudaSynchronize();

    /// <summary>Creates the driver adapter.</summary>
    /// <param name="media">The initialized GStreamer runtime, which releases GstCudaContext references.</param>
    /// <returns>The adapter, as its interface.</returns>
    internal static ICudaDriver Create(IGstMedia media)
    {
        ArgumentNullException.ThrowIfNull(media);
        return new CudaDriver(media);
    }

    // Every native handle a wrapper passes on must be a real one: a zero handle is a programming error caught here, not a
    // crash inside the driver.
    private static nint Required(nint handle, [CallerArgumentExpression(nameof(handle))] string? name = null) =>
        handle != 0 ? handle : throw new ArgumentException("A native handle is required.", name);
}
