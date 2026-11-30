// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Vortice;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Denice.CrossPlatform.Windows.Hardware.Recording;

/// <summary>
/// The owned <see cref="IVideoProcessor"/> adapter: the single owner of the Direct3D 11 video device, video context,
/// processor enumerator and processor. It is <c>internal</c> with a <c>private</c> constructor and handed out only as its
/// interface.
/// </summary>
internal sealed class VideoProcessor : IVideoProcessor
{
    private readonly ID3D11VideoDevice _videoDevice;
    private readonly ID3D11VideoContext _videoContext;
    private ID3D11VideoProcessorEnumerator? _enumerator;
    private ID3D11VideoProcessor? _processor;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private VideoProcessor(ID3D11VideoDevice videoDevice, ID3D11VideoContext videoContext)
    {
        _videoDevice = videoDevice;
        _videoContext = videoContext;
    }

    private ID3D11VideoProcessorEnumerator Enumerator => _enumerator ?? throw new InvalidOperationException("No video conversion is described.");

    private ID3D11VideoProcessor Processor => _processor ?? throw new InvalidOperationException("The video processor is not configured.");

    /// <inheritdoc />
    public void Describe(uint inputWidth, uint inputHeight, uint outputWidth, uint outputHeight)
    {
        _processor?.Dispose();
        _processor = null;
        _enumerator?.Dispose();
        _enumerator = null;
        _enumerator = _videoDevice.CreateVideoProcessorEnumerator(new VideoProcessorContentDescription
        {
            InputFrameFormat = VideoFrameFormat.Progressive,
            InputFrameRate = new Rational(60, 1),
            OutputFrameRate = new Rational(60, 1),
            InputWidth = inputWidth,
            InputHeight = inputHeight,
            OutputWidth = outputWidth,
            OutputHeight = outputHeight,
            Usage = VideoUsage.OptimalQuality,
        });
    }

    /// <inheritdoc />
    public bool SupportsInput(GpuFormat format) =>
        ((uint)Enumerator.CheckVideoProcessorFormat(GpuTexture.ToDxgi(format)) & (uint)VideoProcessorFormatSupport.Input) != 0;

    /// <inheritdoc />
    public bool SupportsNv12Output() =>
        ((uint)Enumerator.CheckVideoProcessorFormat(Format.NV12) & (uint)VideoProcessorFormatSupport.Output) != 0;

    /// <inheritdoc />
    public void Configure(VideoRect source, VideoRect destination, VideoRect target)
    {
        _processor?.Dispose();
        _processor = null;
        _processor = _videoDevice.CreateVideoProcessor(Enumerator, 0);
        ID3D11VideoProcessor processor = _processor;
        _videoContext.VideoProcessorSetStreamFrameFormat(processor, 0, VideoFrameFormat.Progressive);
        _videoContext.VideoProcessorSetStreamAutoProcessingMode(processor, 0, false);
        _videoContext.VideoProcessorSetStreamSourceRect(processor, 0, true, Raw(source));
        _videoContext.VideoProcessorSetStreamDestRect(processor, 0, true, Raw(destination));
        _videoContext.VideoProcessorSetOutputTargetRect(processor, true, Raw(target));
        _videoContext.VideoProcessorSetOutputBackgroundColor(processor, false, new VideoColor { Rgba = new VideoColorRgba { A = 1 } });
        _videoContext.VideoProcessorSetStreamColorSpace(processor, 0, new VideoProcessorColorSpace { RGB_Range = 0, YCbCr_Matrix = 1, Nominal_Range = 2 });
        _videoContext.VideoProcessorSetOutputColorSpace(processor, new VideoProcessorColorSpace { YCbCr_Matrix = 1, Nominal_Range = 1 });
    }

    /// <inheritdoc />
    public void Convert(IGpuTexture source, IGpuTexture destination)
    {
        using ID3D11VideoProcessorInputView inputView = _videoDevice.CreateVideoProcessorInputView(GpuTexture.Native(source), Enumerator, new VideoProcessorInputViewDescription { ViewDimension = VideoProcessorInputViewDimension.Texture2D });
        using ID3D11VideoProcessorOutputView outputView = _videoDevice.CreateVideoProcessorOutputView(GpuTexture.Native(destination), Enumerator, new VideoProcessorOutputViewDescription { ViewDimension = VideoProcessorOutputViewDimension.Texture2D });
        _videoContext.VideoProcessorBlt(Processor, outputView, 0, [new VideoProcessorStream { Enable = true, InputSurface = inputView }]).CheckError();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _processor?.Dispose();
        _enumerator?.Dispose();
        _videoContext.Dispose();
        _videoDevice.Dispose();
    }

    /// <summary>Opens the video device and video context of a device.</summary>
    /// <param name="device">The device.</param>
    /// <param name="commands">The device's immediate context.</param>
    /// <returns>The processor, as its interface.</returns>
    internal static IVideoProcessor Create(ID3D11Device device, ID3D11DeviceContext commands)
    {
        ID3D11VideoDevice videoDevice = device.QueryInterface<ID3D11VideoDevice>();
        try
        {
            return new VideoProcessor(videoDevice, commands.QueryInterface<ID3D11VideoContext>());
        }
        catch
        {
            videoDevice.Dispose();
            throw;
        }
    }

    private static RawRect Raw(VideoRect rect) => new(rect.Left, rect.Top, rect.Right, rect.Bottom);
}
