// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Recording;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// Converts owned composition textures to encoder-owned NV12 storage on the same hardware device. It decides when the
/// processor is described again (a new input size), whether the formats are usable, where the picture goes (centred and
/// aspect-fitted), and how long a conversion may take; every Direct3D call goes through <see cref="IGpuDevice"/>,
/// <see cref="IGpuTexture"/>, <see cref="IGpuFence"/> and <see cref="IVideoProcessor"/>, fetched from the lookup where it
/// is used, so this logic runs against fakes on any machine. The conversion deadline is measured on the lookup's clock.
/// </summary>
internal sealed class WindowsVideoConverter : IDisposable
{
    private static readonly TimeSpan CompletionTimeout = TimeSpan.FromSeconds(10);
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

    /// <summary>Fits the complete source into a new NV12 texture that is never overwritten after submission.</summary>
    /// <param name="source">The completed composition texture.</param>
    /// <returns>The caller-owned GPU conversion result.</returns>
    internal GpuTextureState Convert(GpuTextureState source)
    {
        ArgumentNullException.ThrowIfNull(source);
        IGpuTexture textures = ServiceLookup.Get<IGpuTexture>();
        EnsureProcessor(textures.Layout(source));
        GpuTextureState texture = ServiceLookup.Get<IGpuDevice>().CreateTexture(_device, _width, _height, GpuFormat.Nv12, GpuTextureUse.RenderTarget);
        try
        {
            ServiceLookup.Get<IVideoProcessor>().Convert(_processor, source, texture);
            CompleteConversion();
            return texture;
        }
        catch
        {
            textures.Release(texture);
            throw;
        }
    }

    private void CompleteConversion()
    {
        IGpuFence fences = ServiceLookup.Get<IGpuFence>();
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        GpuFenceState completion = ServiceLookup.Get<IGpuDevice>().CreateFence(_device);
        try
        {
            fences.Signal(completion);
            long started = clock.GetTimestamp();
            while (true)
            {
                int status = fences.Poll(completion);
                if (status < 0)
                {
                    throw new IOException(string.Create(CultureInfo.InvariantCulture, $"GPU video conversion failed: its completion query returned 0x{status:X8}."));
                }

                if (status == 0)
                {
                    return;
                }

                if (clock.GetElapsedTime(started) >= CompletionTimeout)
                {
                    throw new IOException("GPU video conversion did not complete within ten seconds.");
                }

                Thread.Yield();
            }
        }
        finally
        {
            fences.Release(completion);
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
