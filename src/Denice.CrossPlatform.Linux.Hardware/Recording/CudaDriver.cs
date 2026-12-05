// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.CompilerServices;
using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Hardware.Recording;

/// <summary>
/// The owned <see cref="ICudaDriver"/> adapter and the native owner of libcuda (graphics interop) and libgstcuda (the
/// GStreamer CUDA context and memory wrapper). Each member is one native call. A GstCudaContext is a GStreamer object, so
/// its reference is released through the GStreamer owner. It is made only in this assembly's
/// <see cref="Registration.Register"/> and handed out by the lookup as its interface.
/// </summary>
internal sealed partial class CudaDriver : ICudaDriver
{
    private const uint Texture2D = 0x0DE1;
    private const uint ReadOnlyRegistration = 1;
    private const uint NonBlockingStream = 1;
    private const uint EventWithoutTiming = 2;

    /// <summary>Initializes a new instance of the <see cref="CudaDriver"/> class; made only in <see cref="Registration.Register"/>.</summary>
    internal CudaDriver()
    {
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
    public void Release(nint context) => ServiceLookup.Get<IGstMedia>().Release(context);

    /// <inheritdoc />
    public nint NewContextMessage(nint context) => GstNewCudaContextMessage(Required(context));

    /// <inheritdoc />
    public int RegisterImage(out nint resource, uint texture) => CudaRegisterImage(out resource, texture, Texture2D, ReadOnlyRegistration);

    /// <inheritdoc />
    public int Map(nint resource, nint stream) => CudaMapResources(1, Required(resource), stream);

    /// <inheritdoc />
    public int MappedArray(out nint array, nint resource) => CudaGetMappedArray(out array, Required(resource), 0, 0);

    /// <inheritdoc />
    public int Allocate(out ulong device, nuint bytes) => CudaAllocate(out device, bytes != 0 ? bytes : throw new ArgumentOutOfRangeException(nameof(bytes), bytes, "An allocation needs at least one byte."));

    /// <inheritdoc />
    public int CopyArrayToDevice(nint array, ulong device, nuint pitch, nuint height) => CudaCopy(ArrayToDevice(array, device, pitch, height));

    /// <inheritdoc />
    public int CopyArrayToDeviceAsync(nint array, ulong device, nuint pitch, nuint height, nint stream) =>
        CudaCopyAsync(ArrayToDevice(array, device, pitch, height), Required(stream));

    /// <inheritdoc />
    public int CopyDeviceToHost(byte[] host, ulong device)
    {
        ArgumentNullException.ThrowIfNull(host);
        return CudaCopyDeviceToHost(host, device != 0 ? device : throw new ArgumentException("A device pointer is required.", nameof(device)), (nuint)host.Length);
    }

    /// <inheritdoc />
    public int CreateStream(out nint stream) => CudaCreateStream(out stream, NonBlockingStream);

    /// <inheritdoc />
    public int DestroyStream(nint stream) => CudaDestroyStream(Required(stream));

    /// <inheritdoc />
    public int CreateEvent(out nint cudaEvent) => CudaCreateEvent(out cudaEvent, EventWithoutTiming);

    /// <inheritdoc />
    public int RecordEvent(nint cudaEvent, nint stream) => CudaRecordEvent(Required(cudaEvent), Required(stream));

    /// <inheritdoc />
    public int QueryEvent(nint cudaEvent) => CudaQueryEvent(Required(cudaEvent));

    /// <inheritdoc />
    public int DestroyEvent(nint cudaEvent) => CudaDestroyEvent(Required(cudaEvent));

    /// <inheritdoc />
    public int Unmap(nint resource, nint stream) => CudaUnmapResources(1, Required(resource), stream);

    /// <inheritdoc />
    public int Unregister(nint resource) => CudaUnregisterResource(Required(resource));

    /// <inheritdoc />
    public int Free(ulong device) => CudaFree(device != 0 ? device : throw new ArgumentException("A device pointer is required.", nameof(device)));

    /// <inheritdoc />
    public int Synchronize() => CudaSynchronize();

    // A CUDA array copied row by row into tightly pitched device memory.
    private static CudaCopy2D ArrayToDevice(nint array, ulong device, nuint pitch, nuint height) => new()
    {
        SourceType = 3,
        SourceArray = array,
        DestinationType = 2,
        DestinationDevice = device,
        DestinationPitch = pitch,
        WidthBytes = pitch,
        Height = height,
    };

    // Every native handle a wrapper passes on must be a real one: a zero handle is a programming error caught here, not a
    // crash inside the driver.
    private static nint Required(nint handle, [CallerArgumentExpression(nameof(handle))] string? name = null) =>
        handle != 0 ? handle : throw new ArgumentException("A native handle is required.", name);
}
