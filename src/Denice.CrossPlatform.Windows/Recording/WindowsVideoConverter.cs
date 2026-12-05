// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Recording;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// Converts owned composition textures to encoder-owned NV12 storage on the same hardware device, submitted on its immediate
/// context without waiting: the window's frame signal, signalled after the conversion on the same context, says when it
/// has finished (frame-ownership design §5). It decides when the processor is described again (a new input size), whether
/// the formats are usable, and where the picture goes (centred and aspect-fitted); every Direct3D call goes through
/// <see cref="IGpuDevice"/>, <see cref="IGpuTexture"/> and <see cref="IVideoProcessor"/>, fetched from the lookup where it
/// is used, so this logic runs against fakes on any machine.
/// </summary>
internal sealed class WindowsVideoConverter : IDisposable
{
    private readonly GpuDeviceState _device;
    private readonly VideoProcessorState _processor;
    private readonly uint _width;
    private readonly uint _height;
    private bool _configured;
    private uint _inputWidth;
    private uint _inputHeight;

    private WindowsVideoConverter(GpuDeviceState device, VideoProcessorState processor, uint width, uint height)
    {
        _device = device;
        _processor = processor;
        _width = width;
        _height = height;
    }

    /// <inheritdoc />
    public void Dispose() => ServiceLookup.Get<IVideoProcessor>().Release(_processor);

    /// <summary>Creates conversion resources on the shared D3D device.</summary>
    /// <param name="device">The hardware compositor device, borrowed; it outlives the converter.</param>
    /// <param name="width">The fixed even encoder width.</param>
    /// <param name="height">The fixed even encoder height.</param>
    /// <returns>The conversion owner.</returns>
    internal static WindowsVideoConverter Create(GpuDeviceState device, uint width, uint height)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (width == 0 || height == 0 || (width & 1) != 0 || (height & 1) != 0)
        {
            throw new ArgumentException("NV12 encoding requires positive even dimensions.", nameof(width));
        }

        return new WindowsVideoConverter(device, ServiceLookup.Get<IGpuDevice>().CreateVideoProcessor(device), width, height);
    }

    /// <summary>Gets the centred rectangle that fits an input into the output without changing its aspect ratio.</summary>
    /// <param name="inputWidth">The input width.</param>
    /// <param name="inputHeight">The input height.</param>
    /// <param name="width">The output width.</param>
    /// <param name="height">The output height.</param>
    /// <returns>The letterboxed or pillarboxed destination rectangle.</returns>
    internal static VideoRect Letterbox(uint inputWidth, uint inputHeight, uint width, uint height)
    {
        double scale = Math.Min(width / (double)inputWidth, height / (double)inputHeight);
        int fittedWidth = (int)(inputWidth * scale);
        int fittedHeight = (int)(inputHeight * scale);
        int left = ((int)width - fittedWidth) / 2;
        int top = ((int)height - fittedHeight) / 2;
        return new VideoRect(left, top, left + fittedWidth, top + fittedHeight);
    }

    /// <summary>
    /// Submits a fit of the complete source into a new NV12 texture that is never overwritten after submission, and does not
    /// wait for it.
    /// </summary>
    /// <param name="source">The composition texture, drawn earlier on the same device context.</param>
    /// <returns>The caller-owned GPU conversion result, finished once the window's frame signal passes its frame.</returns>
    internal GpuTextureState Convert(GpuTextureState source)
    {
        ArgumentNullException.ThrowIfNull(source);
        IGpuTexture textures = ServiceLookup.Get<IGpuTexture>();
        EnsureProcessor(textures.Layout(source));
        GpuTextureState texture = ServiceLookup.Get<IGpuDevice>().CreateTexture(_device, _width, _height, GpuFormat.Nv12, GpuTextureUse.RenderTarget);
        try
        {
            ServiceLookup.Get<IVideoProcessor>().Convert(_processor, source, texture);
            return texture;
        }
        catch
        {
            textures.Release(texture);
            throw;
        }
    }

    private void EnsureProcessor(GpuTextureLayout input)
    {
        if (_configured && _inputWidth == input.Width && _inputHeight == input.Height)
        {
            return;
        }

        IVideoProcessor processor = ServiceLookup.Get<IVideoProcessor>();
        _configured = false;
        processor.Describe(_processor, input.Width, input.Height, _width, _height);
        if (!processor.SupportsInput(_processor, input.Format) || !processor.SupportsNv12Output(_processor))
        {
            throw new PlatformNotSupportedException("The hardware video processor cannot convert the composition format to NV12.");
        }

        processor.Configure(
            _processor,
            new VideoRect(0, 0, (int)input.Width, (int)input.Height),
            Letterbox(input.Width, input.Height, _width, _height),
            new VideoRect(0, 0, (int)_width, (int)_height));
        _inputWidth = input.Width;
        _inputHeight = input.Height;
        _configured = true;
    }
}
