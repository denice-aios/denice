// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Vortice;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Denice.CrossPlatform.Windows.Hardware.Recording;

/// <summary>
/// The owned <see cref="IVideoProcessor"/> adapter: the single owner of the calls on the Direct3D 11 video device, video
/// context, processor enumerator and processor. It holds no state; each processor is the caller's
/// <see cref="VideoProcessorState"/>. It is made only in this assembly's <see cref="Registration.Register"/> and handed out
/// only as its interface.
/// </summary>
internal sealed class VideoProcessor : IVideoProcessor
{
    /// <summary>Initializes a new instance of the <see cref="VideoProcessor"/> class.</summary>
    internal VideoProcessor()
    {
    }

    /// <inheritdoc />
    public void Describe(VideoProcessorState processor, uint inputWidth, uint inputHeight, uint outputWidth, uint outputHeight)
    {
        ArgumentNullException.ThrowIfNull(processor);
        processor.Processor?.Dispose();
        processor.Processor = null;
        processor.Enumerator?.Dispose();
        processor.Enumerator = null;
        processor.Enumerator = processor.VideoDevice.CreateVideoProcessorEnumerator(new VideoProcessorContentDescription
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
    public bool SupportsInput(VideoProcessorState processor, GpuFormat format) =>
        ((uint)Enumerator(processor).CheckVideoProcessorFormat(GpuTexture.ToDxgi(format)) & (uint)VideoProcessorFormatSupport.Input) != 0;

    /// <inheritdoc />
    public bool SupportsNv12Output(VideoProcessorState processor) =>
        ((uint)Enumerator(processor).CheckVideoProcessorFormat(Format.NV12) & (uint)VideoProcessorFormatSupport.Output) != 0;

    /// <inheritdoc />
    public void Configure(VideoProcessorState processor, VideoRect source, VideoRect destination, VideoRect target)
    {
        ArgumentNullException.ThrowIfNull(processor);
        processor.Processor?.Dispose();
        processor.Processor = null;
        ID3D11VideoProcessor configured = processor.VideoDevice.CreateVideoProcessor(Enumerator(processor), 0);
        processor.Processor = configured;
        ID3D11VideoContext context = processor.VideoContext;
        context.VideoProcessorSetStreamFrameFormat(configured, 0, VideoFrameFormat.Progressive);
        context.VideoProcessorSetStreamAutoProcessingMode(configured, 0, false);
        context.VideoProcessorSetStreamSourceRect(configured, 0, true, Raw(source));
        context.VideoProcessorSetStreamDestRect(configured, 0, true, Raw(destination));
        context.VideoProcessorSetOutputTargetRect(configured, true, Raw(target));
        context.VideoProcessorSetOutputBackgroundColor(configured, false, new VideoColor { Rgba = new VideoColorRgba { A = 1 } });
        context.VideoProcessorSetStreamColorSpace(configured, 0, new VideoProcessorColorSpace { RGB_Range = 0, YCbCr_Matrix = 1, Nominal_Range = 2 });
        context.VideoProcessorSetOutputColorSpace(configured, new VideoProcessorColorSpace { YCbCr_Matrix = 1, Nominal_Range = 1 });
    }

    /// <inheritdoc />
    public void Convert(VideoProcessorState processor, GpuTextureState source, GpuTextureState destination)
    {
        ArgumentNullException.ThrowIfNull(processor);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ID3D11VideoProcessorEnumerator enumerator = Enumerator(processor);
        using ID3D11VideoProcessorInputView inputView = processor.VideoDevice.CreateVideoProcessorInputView(source.Texture, enumerator, new VideoProcessorInputViewDescription { ViewDimension = VideoProcessorInputViewDimension.Texture2D });
        using ID3D11VideoProcessorOutputView outputView = processor.VideoDevice.CreateVideoProcessorOutputView(destination.Texture, enumerator, new VideoProcessorOutputViewDescription { ViewDimension = VideoProcessorOutputViewDimension.Texture2D });
        ID3D11VideoProcessor configured = processor.Processor ?? throw new InvalidOperationException("The video processor is not configured.");
        processor.VideoContext.VideoProcessorBlt(configured, outputView, 0, [new VideoProcessorStream { Enable = true, InputSurface = inputView }]).CheckError();
    }

    /// <inheritdoc />
    public void Release(VideoProcessorState processor)
    {
        ArgumentNullException.ThrowIfNull(processor);
        processor.Processor?.Dispose();
        processor.Enumerator?.Dispose();
        processor.VideoContext.Dispose();
        processor.VideoDevice.Dispose();
    }

    private static ID3D11VideoProcessorEnumerator Enumerator(VideoProcessorState processor)
    {
        ArgumentNullException.ThrowIfNull(processor);
        return processor.Enumerator ?? throw new InvalidOperationException("No video conversion is described.");
    }

    private static RawRect Raw(VideoRect rect) => new(rect.Left, rect.Top, rect.Right, rect.Bottom);
}
