// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;
using Denice.TestHelpers;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A scripted Windows GPU with no hardware: a list of DXGI adapters, where device creation succeeds with a fake device
/// unless an index has a failure HRESULT, and the behaviour of everything those devices make. The hardware assembly hands
/// its callers plain state objects (<see cref="GpuDeviceState"/>, <see cref="GpuTextureState"/>, ...) and takes them back
/// on every call; this fake keeps the fake each state stands for, and the fake each shared handle it made stands for, so a
/// test reads the fake device, texture, fence, shared fence or video processor, and <see cref="Use"/> puts it on the test's
/// layer as every one of those services.
/// </summary>
internal sealed class FakeGraphicsAdapters : IGraphicsAdapters, IGpuDevice, IGpuTexture, IGpuFence, IGpuSharedFence, IVideoProcessor
{
    private readonly DisplayAdapter[] _adapters;
    private readonly Dictionary<object, object> _fakes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<nint, object> _shared = [];
    private long _nextPointer = 0x10_0000;

    /// <summary>Initializes a new instance of the <see cref="FakeGraphicsAdapters"/> class.</summary>
    /// <param name="adapters">The adapters, in DXGI order.</param>
    internal FakeGraphicsAdapters(params DisplayAdapter[] adapters)
    {
        _adapters = adapters;
    }

    /// <summary>Gets the HRESULT device creation fails with, per adapter index.</summary>
    internal Dictionary<uint, int> Failures { get; } = [];

    /// <summary>Gets the adapter indexes a device was asked of, in order.</summary>
    internal List<uint> CreateAttempts { get; } = [];

    /// <summary>Gets the devices created.</summary>
    internal List<FakeGpuDevice> Created { get; } = [];

    /// <summary>Gets the shared handles closed, in order.</summary>
    internal List<nint> ClosedHandles { get; } = [];

    /// <summary>Gets a value indicating whether the adapters were released.</summary>
    internal bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public Handle Open() => new AdapterEnumeration(new GraphicsAdaptersState(null!));

    /// <inheritdoc />
    public bool TryDescribe(Handle adapters, uint index, out DisplayAdapter adapter)
    {
        bool exists = index < _adapters.Length;
        adapter = exists ? _adapters[index] : default;
        return exists;
    }

    /// <inheritdoc />
    public int CreateDevice(Handle adapters, uint index, out Handle? device)
    {
        CreateAttempts.Add(index);
        if (Failures.TryGetValue(index, out int failure))
        {
            device = null;
            return failure;
        }

        FakeGpuDevice created = NewDevice();
        Created.Add(created);
        device = created.State;
        return 0;
    }

    /// <inheritdoc />
    public int CreateDeviceByLuid(Handle adapters, long luid, out Handle? device)
    {
        int index = Array.FindIndex(_adapters, adapter => adapter.Luid == luid);
        if (index < 0)
        {
            // DXGI_ERROR_NOT_FOUND.
            device = null;
            return unchecked((int)0x887A0002);
        }

        return CreateDevice(adapters, (uint)index, out device);
    }

    /// <inheritdoc />
    public void Close(Handle adapters) => IsDisposed = true;

    /// <inheritdoc />
    Handle IGpuDevice.NativePointer(Handle device) => new Direct3DDevicePointer(FakeGpuDevice.Pointer);

    /// <inheritdoc />
    public bool IsMultithreadProtected(Handle device) => Of<FakeGpuDevice>(device).IsMultithreadProtected;

    /// <inheritdoc />
    public DisplayAdapter Adapter(Handle device) => Of<FakeGpuDevice>(device).Adapter;

    /// <inheritdoc />
    public int RemovedReason(Handle device) => Of<FakeGpuDevice>(device).RemovedReason;

    /// <inheritdoc />
    public void ProtectMultithreaded(Handle device) => Of<FakeGpuDevice>(device).ProtectMultithreaded();

    /// <inheritdoc />
    public Handle CreateTexture(Handle device, uint width, uint height, GpuFormat format, GpuTextureUse use) =>
        Of<FakeGpuDevice>(device).CreateTexture(width, height, format, use).State;

    /// <inheritdoc />
    public Handle CreateTexture(Handle device, uint width, uint height, GpuFormat format, GpuTextureUse use, nint pixels, uint rowPitch) =>
        CreateTexture(device, width, height, format, use);

    /// <inheritdoc />
    public Handle BorrowFrame(CefAcceleratedPaintInfo info) => BorrowedTexture.From(info);

    /// <inheritdoc />
    public Handle OpenSharedTexture(Handle device, Handle handle) => Of<FakeGpuDevice>(device).OpenSharedTexture(GpuDevice.SharedHandle(handle)).State;

    /// <inheritdoc />
    public void Copy(Handle device, Handle destination, Handle source) =>
        Of<FakeGpuDevice>(device).Copy(Of<FakeGpuTexture>(destination), Of<FakeGpuTexture>(source));

    /// <inheritdoc />
    public Handle CreateFence(Handle device) => Of<FakeGpuDevice>(device).CreateFence().State;

    /// <inheritdoc />
    public Handle CreateSharedFence(Handle device) => Of<FakeGpuDevice>(device).CreateSharedFence().State;

    /// <inheritdoc />
    public Handle OpenSharedFence(Handle device, Handle handle) =>
        Of<FakeGpuDevice>(device).OpenSharedFence((FakeGpuSharedFence)_shared[((FenceShare)handle).Value]).State;

    /// <inheritdoc />
    public Handle CreateVideoProcessor(Handle device) => Of<FakeGpuDevice>(device).Processor.State;

    /// <inheritdoc />
    void IGpuDevice.Release(Handle device) => Of<FakeGpuDevice>(device).Release();

    /// <inheritdoc />
    public GpuTextureLayout Layout(Handle texture) => Of<FakeGpuTexture>(texture).Layout;

    /// <inheritdoc />
    Handle IGpuTexture.NativePointer(Handle texture) => new Direct3DTexturePointer(Of<FakeGpuTexture>(texture).NativePointer);

    /// <inheritdoc />
    Handle IGpuTexture.CreateSharedHandle(Handle texture) => new TextureShare(Share(Of<FakeGpuTexture>(texture)));

    /// <inheritdoc />
    void IGpuTexture.CloseSharedHandle(Handle handle) => CloseShared(((TextureShare)handle).Value);

    /// <inheritdoc />
    void IGpuTexture.Release(Handle texture) => Of<FakeGpuTexture>(texture).Release();

    /// <inheritdoc />
    public void Signal(Handle fence) => Of<FakeGpuFence>(fence).Signal();

    /// <inheritdoc />
    public int Poll(Handle fence) => Of<FakeGpuFence>(fence).Poll();

    /// <inheritdoc />
    void IGpuFence.Release(Handle fence) => Of<FakeGpuFence>(fence).Release();

    /// <inheritdoc />
    Handle IGpuSharedFence.CreateSharedHandle(Handle fence) => new FenceShare(Share(Of<FakeGpuSharedFence>(fence)));

    /// <inheritdoc />
    void IGpuSharedFence.CloseSharedHandle(Handle handle) => CloseShared(((FenceShare)handle).Value);

    /// <inheritdoc />
    public void Signal(Handle fence, ulong value) => Of<FakeGpuSharedFence>(fence).Signal(value);

    /// <inheritdoc />
    public ulong CompletedValue(Handle fence) => Of<FakeGpuSharedFence>(fence).CompletedValue;

    /// <inheritdoc />
    void IGpuSharedFence.Release(Handle fence) => Of<FakeGpuSharedFence>(fence).Release();

    /// <inheritdoc />
    public void Describe(Handle processor, uint inputWidth, uint inputHeight, uint outputWidth, uint outputHeight) =>
        Of<FakeVideoProcessor>(processor).Describe(inputWidth, inputHeight, outputWidth, outputHeight);

    /// <inheritdoc />
    public bool SupportsInput(Handle processor, GpuFormat format) => Of<FakeVideoProcessor>(processor).InputSupported;

    /// <inheritdoc />
    public bool SupportsNv12Output(Handle processor) => Of<FakeVideoProcessor>(processor).Nv12Supported;

    /// <inheritdoc />
    public void Configure(Handle processor, VideoRect source, VideoRect destination, VideoRect target) =>
        Of<FakeVideoProcessor>(processor).Configure(source, destination, target);

    /// <inheritdoc />
    public void Convert(Handle processor, Handle source, Handle destination) =>
        Of<FakeVideoProcessor>(processor).Convert(Of<FakeGpuTexture>(source), Of<FakeGpuTexture>(destination));

    /// <inheritdoc />
    void IVideoProcessor.Release(Handle processor) => Of<FakeVideoProcessor>(processor).Release();

    /// <summary>Puts this GPU on a test's layer as the adapters, devices, textures, fences, shared fences and video processors.</summary>
    /// <param name="layer">The test's layer.</param>
    /// <returns>The layer, to fake the next service.</returns>
    internal TestLayer Use(TestLayer layer) =>
        layer.Use<IGraphicsAdapters>(this).Use<IGpuDevice>(this).Use<IGpuTexture>(this).Use<IGpuFence>(this).Use<IGpuSharedFence>(this).Use<IVideoProcessor>(this);

    /// <summary>Makes a device on this GPU without an adapter enumeration, as a test that starts from a device does.</summary>
    /// <returns>The device.</returns>
    internal FakeGpuDevice NewDevice()
    {
        var device = new FakeGpuDevice(this, new Direct3DDevice(new GpuDeviceState(null!, null!)), Track(new FakeVideoProcessor()));
        _fakes.Add(device.State, device);
        return device;
    }

    /// <summary>Makes a texture with no GPU memory and a unique fake native pointer.</summary>
    /// <param name="layout">The layout it reports.</param>
    /// <returns>The texture.</returns>
    internal FakeGpuTexture NewTexture(GpuTextureLayout layout)
    {
        _nextPointer += 0x100;
        var texture = new FakeGpuTexture(layout, (nint)_nextPointer);
        _fakes.Add(texture.State, texture);
        return texture;
    }

    /// <summary>Makes a single-level, single-sample texture.</summary>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="format">The pixel format.</param>
    /// <returns>The texture.</returns>
    internal FakeGpuTexture NewTexture(uint width, uint height, GpuFormat format) => NewTexture(new GpuTextureLayout(width, height, format, 1, 1, 1));

    /// <summary>Keeps a fence a device hands out, so its state finds it.</summary>
    /// <param name="fence">The fence.</param>
    /// <returns>The same fence.</returns>
    internal FakeGpuFence Track(FakeGpuFence fence)
    {
        _fakes.TryAdd(fence.State, fence);
        return fence;
    }

    /// <summary>Keeps a shared fence reference a device hands out, so its state finds it.</summary>
    /// <param name="fence">The fence.</param>
    /// <returns>The same fence.</returns>
    internal FakeGpuSharedFence Track(FakeGpuSharedFence fence)
    {
        _fakes.Add(fence.State, fence);
        return fence;
    }

    /// <summary>Gets the fake a state stands for.</summary>
    /// <typeparam name="T">The fake's type.</typeparam>
    /// <param name="state">The state the hardware assembly handed out.</param>
    /// <returns>The fake.</returns>
    internal T Of<T>(object state) => (T)_fakes[state];

    private void CloseShared(nint handle)
    {
        ClosedHandles.Add(handle);
        _ = _shared.Remove(handle);
    }

    private nint Share(object shared)
    {
        _nextPointer += 0x100;
        _shared.Add((nint)_nextPointer, shared);
        return (nint)_nextPointer;
    }

    private FakeVideoProcessor Track(FakeVideoProcessor processor)
    {
        _fakes.Add(processor.State, processor);
        return processor;
    }
}
