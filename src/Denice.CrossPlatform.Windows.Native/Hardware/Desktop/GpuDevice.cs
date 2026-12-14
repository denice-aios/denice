// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IGpuDevice"/> adapter: the single owner of the calls on an <c>ID3D11Device</c> reference and its
/// immediate context. It holds no state; each device is the caller's <see cref="GpuDeviceState"/> (a <see cref="Direct3DDevice"/> handle). It is made only in this
/// assembly's <see cref="Registration.Register"/> and handed out only as its interface.
/// </summary>
internal sealed class GpuDevice : IGpuDevice
{
    /// <summary>Initializes a new instance of the <see cref="GpuDevice"/> class.</summary>
    internal GpuDevice()
    {
    }

    /// <inheritdoc />
    public Handle NativePointer(Handle device)
    {
        GpuDeviceState state = OwnHandles.State<GpuDeviceState>(device);
        return new Direct3DDevicePointer(state.Device.NativePointer);
    }

    /// <inheritdoc />
    public bool IsMultithreadProtected(Handle device)
    {
        GpuDeviceState state = OwnHandles.State<GpuDeviceState>(device);
        using var protection = state.Commands.QueryInterface<ID3D11Multithread>();
        return protection.GetMultithreadProtected();
    }

    /// <inheritdoc />
    public DisplayAdapter Adapter(Handle device)
    {
        GpuDeviceState state = OwnHandles.State<GpuDeviceState>(device);
        using var dxgi = state.Device.QueryInterface<IDXGIDevice>();
        using IDXGIAdapter adapter = dxgi.GetAdapter();
        using var described = adapter.QueryInterface<IDXGIAdapter1>();
        return GraphicsAdapters.Describe(described.Description1);
    }

    /// <inheritdoc />
    public int RemovedReason(Handle device)
    {
        GpuDeviceState state = OwnHandles.State<GpuDeviceState>(device);
        return state.Device.DeviceRemovedReason.Code;
    }

    /// <inheritdoc />
    public void ProtectMultithreaded(Handle device)
    {
        GpuDeviceState state = OwnHandles.State<GpuDeviceState>(device);
        using var protection = state.Commands.QueryInterface<ID3D11Multithread>();
        _ = protection.SetMultithreadProtected(true);
    }

    /// <inheritdoc />
    public Handle CreateTexture(Handle device, uint width, uint height, GpuFormat format, GpuTextureUse use)
    {
        GpuDeviceState state = OwnHandles.State<GpuDeviceState>(device);
        return new Direct3DTexture(new GpuTextureState(state.Device.CreateTexture2D(Describe(width, height, format, use))));
    }

    /// <inheritdoc />
    public Handle CreateTexture(Handle device, uint width, uint height, GpuFormat format, GpuTextureUse use, nint pixels, uint rowPitch)
    {
        GpuDeviceState state = OwnHandles.State<GpuDeviceState>(device);
        return new Direct3DTexture(new GpuTextureState(state.Device.CreateTexture2D(Describe(width, height, format, use), new SubresourceData(pixels, rowPitch, 0))));
    }

    /// <inheritdoc />
    public Handle BorrowFrame(CefAcceleratedPaintInfo info) => BorrowedTexture.From(info);

    /// <inheritdoc />
    public Handle OpenSharedTexture(Handle device, Handle handle)
    {
        GpuDeviceState state = OwnHandles.State<GpuDeviceState>(device);
        nint shared = SharedHandle(handle);

        // OpenSharedResource1 accepts the NT handle current CEF uses. The opened reference is ours; the handle is not closed.
        using var opener = state.Device.QueryInterface<ID3D11Device1>();
        return new Direct3DTexture(new GpuTextureState(opener.OpenSharedResource1<ID3D11Texture2D>(shared)));
    }

    /// <inheritdoc />
    public void Copy(Handle device, Handle destination, Handle source)
    {
        GpuDeviceState state = OwnHandles.State<GpuDeviceState>(device);
        state.Commands.CopyResource(OwnHandles.State<GpuTextureState>(destination).Texture, OwnHandles.State<GpuTextureState>(source).Texture);
    }

    /// <inheritdoc />
    public Handle CreateFence(Handle device)
    {
        GpuDeviceState state = OwnHandles.State<GpuDeviceState>(device);
        return new EventQuery(new GpuFenceState(state.Commands, state.Device.CreateQuery(new QueryDescription(QueryType.Event))));
    }

    /// <inheritdoc />
    public Handle CreateSharedFence(Handle device)
    {
        GpuDeviceState state = OwnHandles.State<GpuDeviceState>(device);
        using var fences = state.Device.QueryInterface<ID3D11Device5>();
        return new SharedFence(new GpuSharedFenceState(state.Commands, fences.CreateFence(0, FenceFlags.Shared)));
    }

    /// <inheritdoc />
    public Handle OpenSharedFence(Handle device, Handle handle)
    {
        GpuDeviceState state = OwnHandles.State<GpuDeviceState>(device);

        // The opened reference is ours; the handle stays its creator's.
        using var fences = state.Device.QueryInterface<ID3D11Device5>();
        return new SharedFence(new GpuSharedFenceState(state.Commands, fences.OpenSharedFence(OwnHandles.Pointer<FenceShare>(handle))));
    }

    /// <inheritdoc />
    public Handle CreateVideoProcessor(Handle device)
    {
        GpuDeviceState state = OwnHandles.State<GpuDeviceState>(device);
        ID3D11VideoDevice videoDevice = state.Device.QueryInterface<ID3D11VideoDevice>();
        try
        {
            return new VideoProcessing(new VideoProcessorState(videoDevice, state.Commands.QueryInterface<ID3D11VideoContext>()));
        }
        catch
        {
            videoDevice.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public void Release(Handle device)
    {
        GpuDeviceState state = OwnHandles.State<GpuDeviceState>(device);
        state.Commands.Dispose();
        state.Device.Dispose();
    }

    /// <summary>Reads the NT handle a shared texture handle this assembly made holds: a <see cref="BorrowedTexture"/> or a
    /// <see cref="TextureShare"/>.</summary>
    /// <param name="handle">The handle.</param>
    /// <returns>The NT handle.</returns>
    /// <exception cref="ArgumentException">The handle is neither.</exception>
    internal static nint SharedHandle(Handle? handle) =>
        handle is BorrowedTexture ? OwnHandles.Pointer<BorrowedTexture>(handle) : OwnHandles.Pointer<TextureShare>(handle);

    private static Texture2DDescription Describe(uint width, uint height, GpuFormat format, GpuTextureUse use) => new()
    {
        Width = width,
        Height = height,
        MipLevels = 1,
        ArraySize = 1,
        Format = GpuTexture.ToDxgi(format),
        SampleDescription = new SampleDescription(1, 0),
        Usage = ResourceUsage.Default,
        BindFlags = (use.HasFlag(GpuTextureUse.RenderTarget) ? BindFlags.RenderTarget : BindFlags.None)
            | (use.HasFlag(GpuTextureUse.ShaderResource) ? BindFlags.ShaderResource : BindFlags.None),
        CPUAccessFlags = CpuAccessFlags.None,
        MiscFlags = use.HasFlag(GpuTextureUse.Shared) ? ResourceOptionFlags.SharedNTHandle | ResourceOptionFlags.Shared : ResourceOptionFlags.None,
    };
}
