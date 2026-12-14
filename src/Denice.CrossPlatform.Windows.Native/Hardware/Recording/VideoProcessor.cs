// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;
using Vortice;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>
/// The owned <see cref="IVideoProcessor"/> adapter: the single owner of the calls on the Direct3D 11 video device, video
/// context, processor enumerator and processor. It holds no state; each processor is the caller's
/// <see cref="VideoProcessorState"/> (a <see cref="VideoProcessing"/> handle). It is made only in this assembly's <see cref="Registration.Register"/> and handed out
/// only as its interface.
/// </summary>
internal sealed class VideoProcessor : IVideoProcessor
{
    /// <summary>Initializes a new instance of the <see cref="VideoProcessor"/> class.</summary>
    internal VideoProcessor()
    {
    }

    /// <inheritdoc />
    public void Describe(Handle processor, uint inputWidth, uint inputHeight, uint outputWidth, uint outputHeight)
    {
        VideoProcessorState state = OwnHandles.State<VideoProcessorState>(processor);
        state.Processor?.Dispose();
        state.Processor = null;
        state.Enumerator?.Dispose();
        state.Enumerator = null;
        state.Enumerator = state.VideoDevice.CreateVideoProcessorEnumerator(new VideoProcessorContentDescription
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
    public bool SupportsInput(Handle processor, GpuFormat format) =>
        ((uint)Enumerator(OwnHandles.State<VideoProcessorState>(processor)).CheckVideoProcessorFormat(GpuTexture.ToDxgi(format)) & (uint)VideoProcessorFormatSupport.Input) != 0;

    /// <inheritdoc />
    public bool SupportsNv12Output(Handle processor) =>
        ((uint)Enumerator(OwnHandles.State<VideoProcessorState>(processor)).CheckVideoProcessorFormat(Format.NV12) & (uint)VideoProcessorFormatSupport.Output) != 0;

    /// <inheritdoc />
    public void Configure(Handle processor, VideoRect source, VideoRect destination, VideoRect target)
    {
        VideoProcessorState state = OwnHandles.State<VideoProcessorState>(processor);
        state.Processor?.Dispose();
        state.Processor = null;
        ID3D11VideoProcessor configured = state.VideoDevice.CreateVideoProcessor(Enumerator(state), 0);
        state.Processor = configured;
        ID3D11VideoContext context = state.VideoContext;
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
    public void Convert(Handle processor, Handle source, Handle destination)
    {
        VideoProcessorState state = OwnHandles.State<VideoProcessorState>(processor);
        ID3D11VideoProcessorEnumerator enumerator = Enumerator(state);
        using ID3D11VideoProcessorInputView inputView = state.VideoDevice.CreateVideoProcessorInputView(OwnHandles.State<GpuTextureState>(source).Texture, enumerator, new VideoProcessorInputViewDescription { ViewDimension = VideoProcessorInputViewDimension.Texture2D });
        using ID3D11VideoProcessorOutputView outputView = state.VideoDevice.CreateVideoProcessorOutputView(OwnHandles.State<GpuTextureState>(destination).Texture, enumerator, new VideoProcessorOutputViewDescription { ViewDimension = VideoProcessorOutputViewDimension.Texture2D });
        ID3D11VideoProcessor configured = state.Processor ?? throw new InvalidOperationException("The video processor is not configured.");
        state.VideoContext.VideoProcessorBlt(configured, outputView, 0, [new VideoProcessorStream { Enable = true, InputSurface = inputView }]).CheckError();
    }

    /// <inheritdoc />
    public void Release(Handle processor)
    {
        VideoProcessorState state = OwnHandles.State<VideoProcessorState>(processor);
        state.Processor?.Dispose();
        state.Enumerator?.Dispose();
        state.VideoContext.Dispose();
        state.VideoDevice.Dispose();
    }

    private static ID3D11VideoProcessorEnumerator Enumerator(VideoProcessorState processor) =>
        processor.Enumerator ?? throw new InvalidOperationException("No video conversion is described.");

    private static RawRect Raw(VideoRect rect) => new(rect.Left, rect.Top, rect.Right, rect.Bottom);
}
