// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Recording;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IGpuDevice"/> adapter: the single owner of the calls on an <c>ID3D11Device</c> reference and its
/// immediate context. It holds no state; each device is the caller's <see cref="GpuDeviceState"/>. It is made only in this
/// assembly's <see cref="Registration.Register"/> and handed out only as its interface.
/// </summary>
internal sealed class GpuDevice : IGpuDevice
{
    /// <summary>Initializes a new instance of the <see cref="GpuDevice"/> class.</summary>
    internal GpuDevice()
    {
    }

    /// <inheritdoc />
    public nint NativePointer(GpuDeviceState device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return device.Device.NativePointer;
    }

    /// <inheritdoc />
    public bool IsMultithreadProtected(GpuDeviceState device)
    {
        ArgumentNullException.ThrowIfNull(device);
        using var protection = device.Commands.QueryInterface<ID3D11Multithread>();
        return protection.GetMultithreadProtected();
    }

    /// <inheritdoc />
    public DisplayAdapter Adapter(GpuDeviceState device)
    {
        ArgumentNullException.ThrowIfNull(device);
        using var dxgi = device.Device.QueryInterface<IDXGIDevice>();
        using IDXGIAdapter adapter = dxgi.GetAdapter();
        using var described = adapter.QueryInterface<IDXGIAdapter1>();
        return GraphicsAdapters.Describe(described.Description1);
    }

    /// <inheritdoc />
    public int RemovedReason(GpuDeviceState device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return device.Device.DeviceRemovedReason.Code;
    }

    /// <inheritdoc />
    public void ProtectMultithreaded(GpuDeviceState device)
    {
        ArgumentNullException.ThrowIfNull(device);
        using var protection = device.Commands.QueryInterface<ID3D11Multithread>();
        _ = protection.SetMultithreadProtected(true);
    }

    /// <inheritdoc />
    public GpuTextureState CreateTexture(GpuDeviceState device, uint width, uint height, GpuFormat format, GpuTextureUse use)
    {
        ArgumentNullException.ThrowIfNull(device);
        return new GpuTextureState(device.Device.CreateTexture2D(Describe(width, height, format, use)));
    }

    /// <inheritdoc />
    public GpuTextureState CreateTexture(GpuDeviceState device, uint width, uint height, GpuFormat format, GpuTextureUse use, nint pixels, uint rowPitch)
    {
        ArgumentNullException.ThrowIfNull(device);
        return new GpuTextureState(device.Device.CreateTexture2D(Describe(width, height, format, use), new SubresourceData(pixels, rowPitch, 0)));
    }

    /// <inheritdoc />
    public GpuTextureState OpenSharedTexture(GpuDeviceState device, nint handle)
    {
        ArgumentNullException.ThrowIfNull(device);

        // OpenSharedResource1 accepts the NT handle current CEF uses. The opened reference is ours; the handle is not closed.
        using var opener = device.Device.QueryInterface<ID3D11Device1>();
        return new GpuTextureState(opener.OpenSharedResource1<ID3D11Texture2D>(handle));
    }

    /// <inheritdoc />
    public void Copy(GpuDeviceState device, GpuTextureState destination, GpuTextureState source)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(source);
        device.Commands.CopyResource(destination.Texture, source.Texture);
    }

    /// <inheritdoc />
    public GpuFenceState CreateFence(GpuDeviceState device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return new GpuFenceState(device.Commands, device.Device.CreateQuery(new QueryDescription(QueryType.Event)));
    }

    /// <inheritdoc />
    public GpuSharedFenceState CreateSharedFence(GpuDeviceState device)
    {
        ArgumentNullException.ThrowIfNull(device);
        using var fences = device.Device.QueryInterface<ID3D11Device5>();
        return new GpuSharedFenceState(device.Commands, fences.CreateFence(0, FenceFlags.Shared));
    }

    /// <inheritdoc />
    public GpuSharedFenceState OpenSharedFence(GpuDeviceState device, nint handle)
    {
        ArgumentNullException.ThrowIfNull(device);

        // The opened reference is ours; the handle stays its creator's.
        using var fences = device.Device.QueryInterface<ID3D11Device5>();
        return new GpuSharedFenceState(device.Commands, fences.OpenSharedFence(handle));
    }

    /// <inheritdoc />
    public VideoProcessorState CreateVideoProcessor(GpuDeviceState device)
    {
        ArgumentNullException.ThrowIfNull(device);
        ID3D11VideoDevice videoDevice = device.Device.QueryInterface<ID3D11VideoDevice>();
        try
        {
            return new VideoProcessorState(videoDevice, device.Commands.QueryInterface<ID3D11VideoContext>());
        }
        catch
        {
            videoDevice.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public void Release(GpuDeviceState device)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.Commands.Dispose();
        device.Device.Dispose();
    }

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
