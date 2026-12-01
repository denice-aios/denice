// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.CrossPlatform.Windows.Hardware.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>A video processor with no GPU: it records each description, configuration and conversion, and can refuse formats or fail a conversion.</summary>
internal sealed class FakeVideoProcessor : IVideoProcessor
{
    /// <summary>Gets or sets a value indicating whether the described conversion accepts the input format.</summary>
    internal bool InputSupported { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the described conversion writes NV12.</summary>
    internal bool Nv12Supported { get; set; } = true;

    /// <summary>Gets or sets the failure a conversion throws.</summary>
    internal Exception? ConvertFailure { get; set; }

    /// <summary>Gets the descriptions: input width and height, output width and height.</summary>
    internal List<Description> Described { get; } = [];

    /// <summary>Gets the configurations.</summary>
    internal List<Configuration> Configured { get; } = [];

    /// <summary>Gets the conversions.</summary>
    internal List<Conversion> Conversions { get; } = [];

    /// <summary>Gets a value indicating whether the processor was released.</summary>
    internal bool IsDisposed { get; private set; }

    /// <inheritdoc />
    public void Describe(uint inputWidth, uint inputHeight, uint outputWidth, uint outputHeight) =>
        Described.Add(new Description(inputWidth, inputHeight, outputWidth, outputHeight));

    /// <inheritdoc />
    public bool SupportsInput(GpuFormat format) => InputSupported;

    /// <inheritdoc />
    public bool SupportsNv12Output() => Nv12Supported;

    /// <inheritdoc />
    public void Configure(VideoRect source, VideoRect destination, VideoRect target) =>
        Configured.Add(new Configuration(source, destination, target));

    /// <inheritdoc />
    public void Convert(IGpuTexture source, IGpuTexture destination)
    {
        if (ConvertFailure is { } failure)
        {
            throw failure;
        }

        Conversions.Add(new Conversion(source, destination));
    }

    /// <inheritdoc />
    public void Dispose() => IsDisposed = true;

    /// <summary>One described conversion.</summary>
    /// <param name="InputWidth">The input width.</param>
    /// <param name="InputHeight">The input height.</param>
    /// <param name="OutputWidth">The output width.</param>
    /// <param name="OutputHeight">The output height.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Description(uint InputWidth, uint InputHeight, uint OutputWidth, uint OutputHeight);

    /// <summary>One configuration.</summary>
    /// <param name="Source">The input rectangle.</param>
    /// <param name="Destination">The output rectangle the input is scaled into.</param>
    /// <param name="Target">The whole output rectangle.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Configuration(VideoRect Source, VideoRect Destination, VideoRect Target);

    /// <summary>One conversion.</summary>
    /// <param name="Source">The input texture.</param>
    /// <param name="Destination">The NV12 texture.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Conversion(IGpuTexture Source, IGpuTexture Destination);
}
