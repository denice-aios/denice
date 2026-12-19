// Copyright (c) Denice.ai. All rights reserved.

using Vortice.Direct3D11;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>
/// One device's hardware video processing (the plain half of <see cref="IVideoProcessor"/>): the video device and context,
/// and the processor enumerator and processor of the conversion described last. Its holder keeps it in a field and
/// releases it through <see cref="IVideoProcessor.Release"/>.
/// </summary>
internal sealed class VideoProcessorState
{
    /// <summary>Initializes a new instance of the <see cref="VideoProcessorState"/> class.</summary>
    /// <param name="videoDevice">The owned video device.</param>
    /// <param name="videoContext">The owned video context.</param>
    internal VideoProcessorState(ID3D11VideoDevice videoDevice, ID3D11VideoContext videoContext)
    {
        VideoDevice = videoDevice;
        VideoContext = videoContext;
    }

    /// <summary>Gets the owned video device.</summary>
    internal ID3D11VideoDevice VideoDevice { get; }

    /// <summary>Gets the owned video context.</summary>
    internal ID3D11VideoContext VideoContext { get; }

    /// <summary>Gets or sets the processor enumerator of the described conversion, or null before one is described.</summary>
    internal ID3D11VideoProcessorEnumerator? Enumerator { get; set; }

    /// <summary>Gets or sets the configured processor, or null before one is configured.</summary>
    internal ID3D11VideoProcessor? Processor { get; set; }
}
