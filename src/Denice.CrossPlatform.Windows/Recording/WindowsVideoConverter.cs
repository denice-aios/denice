// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Recording;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// Converts owned composition textures to encoder-owned NV12 storage on the same hardware device. It decides when the
/// processor is described again (a new input size), whether the formats are usable, where the picture goes (centred and
/// aspect-fitted), and how long a conversion may take; every Direct3D call goes through <see cref="IGpuDevice"/> and
/// <see cref="IVideoProcessor"/>, so this logic runs against fakes on any machine.
/// </summary>
internal sealed class WindowsVideoConverter : IDisposable
{
    private static readonly TimeSpan CompletionTimeout = TimeSpan.FromSeconds(10);
    private readonly IGpuDevice _device;
    private readonly IVideoProcessor _processor;
    private readonly TimeProvider _clock;
    private readonly uint _width;
    private readonly uint _height;
    private bool _configured;
    private uint _inputWidth;
    private uint _inputHeight;

    private WindowsVideoConverter(IGpuDevice device, IVideoProcessor processor, uint width, uint height, TimeProvider clock)
    {
        _clock = clock;
        _device = device;
        _processor = processor;
        _width = width;
        _height = height;
    }

    /// <inheritdoc />
    public void Dispose() => _processor.Dispose();

    /// <summary>Creates conversion resources on the shared D3D device.</summary>
    /// <param name="device">The hardware compositor device, borrowed; it outlives the converter.</param>
    /// <param name="width">The fixed even encoder width.</param>
    /// <param name="height">The fixed even encoder height.</param>
    /// <param name="clock">The injected scheduling clock.</param>
    /// <returns>The conversion owner.</returns>
    internal static WindowsVideoConverter Create(IGpuDevice device, uint width, uint height, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(clock);
        if (width == 0 || height == 0 || (width & 1) != 0 || (height & 1) != 0)
        {
            throw new ArgumentException("NV12 encoding requires positive even dimensions.", nameof(width));
        }

        return new WindowsVideoConverter(device, device.CreateVideoProcessor(), width, height, clock);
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
    internal IGpuTexture Convert(IGpuTexture source)
    {
        ArgumentNullException.ThrowIfNull(source);
        EnsureProcessor(source.Layout);
        IGpuTexture texture = _device.CreateTexture(_width, _height, GpuFormat.Nv12, GpuTextureUse.RenderTarget);
        try
        {
            _processor.Convert(source, texture);
            CompleteConversion();
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    private void CompleteConversion()
    {
        using IGpuFence completion = _device.CreateFence();
        completion.Signal();
        long started = _clock.GetTimestamp();
        while (true)
        {
            int status = completion.Poll();
            if (status < 0)
            {
                throw new IOException(string.Create(CultureInfo.InvariantCulture, $"GPU video conversion failed: its completion query returned 0x{status:X8}."));
            }

            if (status == 0)
            {
                return;
            }

            if (_clock.GetElapsedTime(started) >= CompletionTimeout)
            {
                throw new IOException("GPU video conversion did not complete within ten seconds.");
            }

            Thread.Yield();
        }
    }

    private void EnsureProcessor(GpuTextureLayout input)
    {
        if (_configured && _inputWidth == input.Width && _inputHeight == input.Height)
        {
            return;
        }

        _configured = false;
        _processor.Describe(input.Width, input.Height, _width, _height);
        if (!_processor.SupportsInput(input.Format) || !_processor.SupportsNv12Output())
        {
            throw new PlatformNotSupportedException("The hardware video processor cannot convert the composition format to NV12.");
        }

        _processor.Configure(
            new VideoRect(0, 0, (int)input.Width, (int)input.Height),
            Letterbox(input.Width, input.Height, _width, _height),
            new VideoRect(0, 0, (int)_width, (int)_height));
        _inputWidth = input.Width;
        _inputHeight = input.Height;
        _configured = true;
    }
}
