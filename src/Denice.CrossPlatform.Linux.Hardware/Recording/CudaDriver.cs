// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Hardware.Recording;

/// <summary>
/// The owned <see cref="ICudaDriver"/> adapter over libcuda's GL interop and libgstcuda's context. Stateless: each member
/// is one native call. It is <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed class CudaDriver : ICudaDriver
{
    private const uint Texture2D = 0x0DE1;
    private const uint ReadOnlyRegistration = 1;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private CudaDriver()
    {
    }

    /// <inheritdoc />
    public int Initialize() => CudaNative.Initialize(0);

    /// <inheritdoc />
    public int GetGlDevice(out uint count, out int device) => CudaNative.GetGlDevices(out count, out device, 1, 1);

    /// <inheritdoc />
    public bool LoadGstCuda() => GstNative.LoadCudaDriver() != 0;

    /// <inheritdoc />
    public nint NewContext(uint device) => GstNative.NewCudaContext(device);

    /// <inheritdoc />
    public bool Push(nint context) => GstNative.PushCudaContext(context) != 0;

    /// <inheritdoc />
    public bool Pop(out nint popped) => GstNative.PopCudaContext(out popped) != 0;

    /// <inheritdoc />
    public nint Handle(nint context) => GstNative.GetCudaContextHandle(context);

    /// <inheritdoc />
    public void Release(nint context) => GstNative.Unref(context);

    /// <inheritdoc />
    public int RegisterImage(out nint resource, uint texture) => CudaNative.RegisterImage(out resource, texture, Texture2D, ReadOnlyRegistration);

    /// <inheritdoc />
    public int Map(nint resource) => CudaNative.MapResources(1, in resource, 0);

    /// <inheritdoc />
    public int MappedArray(out nint array, nint resource) => CudaNative.GetMappedArray(out array, resource, 0, 0);

    /// <inheritdoc />
    public int Allocate(out ulong device, nuint bytes) => CudaNative.Allocate(out device, bytes);

    /// <inheritdoc />
    public int CopyArrayToDevice(nint array, ulong device, nuint pitch, nuint height)
    {
        var copy = new CudaNative.Copy2D
        {
            SourceType = 3,
            SourceArray = array,
            DestinationType = 2,
            DestinationDevice = device,
            DestinationPitch = pitch,
            WidthBytes = pitch,
            Height = height,
        };
        return CudaNative.Copy(in copy);
    }

    /// <inheritdoc />
    public int Unmap(nint resource) => CudaNative.UnmapResources(1, in resource, 0);

    /// <inheritdoc />
    public int Unregister(nint resource) => CudaNative.UnregisterResource(resource);

    /// <inheritdoc />
    public int Free(ulong device) => CudaNative.Free(device);

    /// <inheritdoc />
    public int Synchronize() => CudaNative.Synchronize();

    /// <summary>Creates the driver adapter.</summary>
    /// <returns>The adapter, as its interface.</returns>
    internal static ICudaDriver Create() => new CudaDriver();
}
