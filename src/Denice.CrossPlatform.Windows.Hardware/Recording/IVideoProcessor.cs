// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Desktop;

namespace Denice.CrossPlatform.Windows.Hardware.Recording;

/// <summary>
/// The device's hardware video processor converting composed RGB textures to NV12 for the encoder. Each member is one
/// native step; the converter that holds the processor decides when to describe a new input, whether the formats are
/// usable, and where the picture goes (the letterbox), so that logic runs against a fake on any machine. It is the
/// behaviour half of a processor: the processor is a <see cref="VideoProcessorState"/> its owner holds, opened by
/// <see cref="IGpuDevice.CreateVideoProcessor"/>.
/// </summary>
internal interface IVideoProcessor
{
    /// <summary>Describes a progressive 60 Hz conversion between two sizes, replacing any earlier description and processor.</summary>
    /// <param name="processor">The processor.</param>
    /// <param name="inputWidth">The input pixel width.</param>
    /// <param name="inputHeight">The input pixel height.</param>
    /// <param name="outputWidth">The output pixel width.</param>
    /// <param name="outputHeight">The output pixel height.</param>
    void Describe(VideoProcessorState processor, uint inputWidth, uint inputHeight, uint outputWidth, uint outputHeight);

    /// <summary>Gets a value indicating whether the described conversion accepts an input format.</summary>
    /// <param name="processor">The processor.</param>
    /// <param name="format">The input format.</param>
    /// <returns>Whether the format is a supported input.</returns>
    bool SupportsInput(VideoProcessorState processor, GpuFormat format);

    /// <summary>Gets a value indicating whether the described conversion can write NV12.</summary>
    /// <param name="processor">The processor.</param>
    /// <returns>Whether NV12 is a supported output.</returns>
    bool SupportsNv12Output(VideoProcessorState processor);

    /// <summary>
    /// Creates the processor for the described conversion and sets its rectangles, a black background, and BT.709 colour
    /// (full-range RGB in, limited-range NV12 out).
    /// </summary>
    /// <param name="processor">The processor.</param>
    /// <param name="source">The input rectangle read.</param>
    /// <param name="destination">The output rectangle the input is scaled into.</param>
    /// <param name="target">The whole output rectangle.</param>
    void Configure(VideoProcessorState processor, VideoRect source, VideoRect destination, VideoRect target);

    /// <summary>Submits one conversion of a texture into an NV12 texture of the output size.</summary>
    /// <param name="processor">The processor.</param>
    /// <param name="source">The input texture.</param>
    /// <param name="destination">The NV12 output texture.</param>
    void Convert(VideoProcessorState processor, GpuTextureState source, GpuTextureState destination);

    /// <summary>Releases the processor, its enumerator, the video context and the video device.</summary>
    /// <param name="processor">The processor.</param>
    void Release(VideoProcessorState processor);
}
