// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Recording;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Denice.CrossPlatform.Windows.Hardware.Desktop;

/// <summary>
/// The owned <see cref="IGpuDevice"/> adapter: the single owner of the <c>ID3D11Device</c> reference and its immediate
/// context. It is <c>internal</c> with a <c>private</c> constructor and handed out only as its interface.
/// </summary>
internal sealed class GpuDevice : IGpuDevice
{
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _commands;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private GpuDevice(ID3D11Device device)
    {
        _device = device;

        // Vortice caches this wrapper on the device; this owner releases it once.
        _commands = device.ImmediateContext;
    }

    /// <inheritdoc />
    public nint NativePointer => _device.NativePointer;

    /// <inheritdoc />
    public bool IsMultithreadProtected
    {
        get
        {
            using var protection = _commands.QueryInterface<ID3D11Multithread>();
            return protection.GetMultithreadProtected();
        }
    }

    /// <inheritdoc />
    public DisplayAdapter Adapter
    {
        get
        {
            using var device = _device.QueryInterface<IDXGIDevice>();
            using IDXGIAdapter adapter = device.GetAdapter();
            using var described = adapter.QueryInterface<IDXGIAdapter1>();
            AdapterDescription1 description = described.Description1;
            return new DisplayAdapter(description.Description, description.VendorId, description.DeviceId, (description.Flags & AdapterFlags.Software) == AdapterFlags.Software);
        }
    }

    /// <inheritdoc />
    public int RemovedReason => _device.DeviceRemovedReason.Code;

    /// <inheritdoc />
    public void ProtectMultithreaded()
    {
        using var protection = _commands.QueryInterface<ID3D11Multithread>();
        _ = protection.SetMultithreadProtected(true);
    }

    /// <inheritdoc />
    public IGpuTexture CreateTexture(uint width, uint height, GpuFormat format, GpuTextureUse use) =>
        GpuTexture.Own(_device.CreateTexture2D(Describe(width, height, format, use)));

    /// <inheritdoc />
    public IGpuTexture CreateTexture(uint width, uint height, GpuFormat format, GpuTextureUse use, nint pixels, uint rowPitch) =>
        GpuTexture.Own(_device.CreateTexture2D(Describe(width, height, format, use), new SubresourceData(pixels, rowPitch, 0)));

    /// <inheritdoc />
    public IGpuTexture OpenSharedTexture(nint handle)
    {
        // OpenSharedResource1 accepts the NT handle current CEF uses. The opened reference is ours; the handle is not closed.
        using var device = _device.QueryInterface<ID3D11Device1>();
        return GpuTexture.Own(device.OpenSharedResource1<ID3D11Texture2D>(handle));
    }

    /// <inheritdoc />
    public void Copy(IGpuTexture destination, IGpuTexture source) =>
        _commands.CopyResource(GpuTexture.Native(destination), GpuTexture.Native(source));

    /// <inheritdoc />
    public IGpuFence CreateFence() => GpuFence.Create(_device, _commands);

    /// <inheritdoc />
    public IVideoProcessor CreateVideoProcessor() => VideoProcessor.Create(_device, _commands);

    /// <inheritdoc />
    public void Dispose()
    {
        _commands.Dispose();
        _device.Dispose();
    }

    /// <summary>Takes ownership of a device reference.</summary>
    /// <param name="device">The reference, released when the returned device is disposed.</param>
    /// <returns>The device, as its interface.</returns>
    internal static IGpuDevice Own(ID3D11Device device) => new GpuDevice(device);

    /// <summary>Gets the native device behind a device this assembly created.</summary>
    /// <param name="device">The device.</param>
    /// <returns>The borrowed native device.</returns>
    /// <exception cref="ArgumentException">The device did not come from this assembly.</exception>
    internal static ID3D11Device Native(IGpuDevice device) =>
        device is GpuDevice owned ? owned._device : throw new ArgumentException("The device is not a Direct3D 11 device of this assembly.", nameof(device));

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
        MiscFlags = ResourceOptionFlags.None,
    };
}
