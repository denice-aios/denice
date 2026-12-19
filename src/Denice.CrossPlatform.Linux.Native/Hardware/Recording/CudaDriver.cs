// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.CompilerServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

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
    public Handle? Pop() => GstPopCudaContext(out nint popped) != 0 && popped != 0 ? new CudaDriverContext(popped) : null;

    /// <inheritdoc />
    public Handle Handle(nint context) => new CudaDriverContext(GstGetCudaContextHandle(Required(context)));

    /// <inheritdoc />
    public void Release(nint context) => ServiceLookup.Get<IGstMedia>().Release(context);

    /// <inheritdoc />
    public nint NewContextMessage(nint context) => GstNewCudaContextMessage(Required(context));

    /// <inheritdoc />
    public int RegisterImage(out Handle? resource, uint texture)
    {
        int status = CudaRegisterImage(out nint registered, texture, Texture2D, ReadOnlyRegistration);
        resource = status == 0 && registered != 0 ? new CudaGraphicsResource(registered) : null;
        return status;
    }

    /// <inheritdoc />
    public int Map(Handle resource, Handle? stream) => CudaMapResources(1, OwnHandles.Pointer<CudaGraphicsResource>(resource), OptionalStream(stream));

    /// <inheritdoc />
    public int MappedArray(out Handle? array, Handle resource)
    {
        int status = CudaGetMappedArray(out nint mapped, OwnHandles.Pointer<CudaGraphicsResource>(resource), 0, 0);
        array = status == 0 && mapped != 0 ? new CudaArray(mapped) : null;
        return status;
    }

    /// <inheritdoc />
    public int Allocate(out ulong device, nuint bytes) => CudaAllocate(out device, bytes != 0 ? bytes : throw new ArgumentOutOfRangeException(nameof(bytes), bytes, "An allocation needs at least one byte."));

    /// <inheritdoc />
    public int CopyArrayToDevice(Handle array, ulong device, nuint pitch, nuint height) => CudaCopy(ArrayToDevice(array, device, pitch, height));

    /// <inheritdoc />
    public int CopyArrayToDeviceAsync(Handle array, ulong device, nuint pitch, nuint height, Handle stream) =>
        CudaCopyAsync(ArrayToDevice(array, device, pitch, height), OwnHandles.Pointer<CudaStream>(stream));

    /// <inheritdoc />
    public int CopyDeviceToHost(byte[] host, ulong device)
    {
        ArgumentNullException.ThrowIfNull(host);
        return CudaCopyDeviceToHost(host, device != 0 ? device : throw new ArgumentException("A device pointer is required.", nameof(device)), (nuint)host.Length);
    }

    /// <inheritdoc />
    public int CreateStream(out Handle? stream)
    {
        int status = CudaCreateStream(out nint created, NonBlockingStream);
        stream = status == 0 && created != 0 ? new CudaStream(created) : null;
        return status;
    }

    /// <inheritdoc />
    public int DestroyStream(Handle stream) => CudaDestroyStream(OwnHandles.Pointer<CudaStream>(stream));

    /// <inheritdoc />
    public int CreateEvent(out Handle? cudaEvent)
    {
        int status = CudaCreateEvent(out nint created, EventWithoutTiming);
        cudaEvent = status == 0 && created != 0 ? new CudaEvent(created) : null;
        return status;
    }

    /// <inheritdoc />
    public int RecordEvent(Handle cudaEvent, Handle stream) => CudaRecordEvent(OwnHandles.Pointer<CudaEvent>(cudaEvent), OwnHandles.Pointer<CudaStream>(stream));

    /// <inheritdoc />
    public int QueryEvent(Handle cudaEvent) => CudaQueryEvent(OwnHandles.Pointer<CudaEvent>(cudaEvent));

    /// <inheritdoc />
    public int DestroyEvent(Handle cudaEvent) => CudaDestroyEvent(OwnHandles.Pointer<CudaEvent>(cudaEvent));

    /// <inheritdoc />
    public int Unmap(Handle resource, Handle? stream) => CudaUnmapResources(1, OwnHandles.Pointer<CudaGraphicsResource>(resource), OptionalStream(stream));

    /// <inheritdoc />
    public int Unregister(Handle resource) => CudaUnregisterResource(OwnHandles.Pointer<CudaGraphicsResource>(resource));

    /// <inheritdoc />
    public int Free(ulong device) => CudaFree(device != 0 ? device : throw new ArgumentException("A device pointer is required.", nameof(device)));

    /// <inheritdoc />
    public int Synchronize() => CudaSynchronize();

    // A CUDA array copied row by row into tightly pitched device memory.
    private static CudaCopy2D ArrayToDevice(Handle array, ulong device, nuint pitch, nuint height) => new()
    {
        SourceType = 3,
        SourceArray = OwnHandles.Pointer<CudaArray>(array),
        DestinationType = 2,
        DestinationDevice = device,
        DestinationPitch = pitch,
        WidthBytes = pitch,
        Height = height,
    };

    // A stream this adapter made, or zero (the default stream) for none.
    private static nint OptionalStream(Handle? stream) => stream is null ? 0 : OwnHandles.Pointer<CudaStream>(stream);

    // Every native handle a wrapper passes on must be a real one: a zero handle is a programming error caught here, not a
    // crash inside the driver.
    private static nint Required(nint handle, [CallerArgumentExpression(nameof(handle))] string? name = null) =>
        handle != 0 ? handle : throw new ArgumentException("A native handle is required.", name);
}
