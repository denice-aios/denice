// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Desktop;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// One of a browser layer's pictures (frame-ownership design, Decision 2B): a shareable texture on the main thread's import
/// device, and the draw device's reference to the same texture, opened once through its NT handle. The main thread makes
/// and frees it (<see cref="WindowsSharedFrame"/>); the frames thread only draws <see cref="Drawn"/>.
/// </summary>
internal sealed class WindowsPicture
{
    /// <summary>Initializes a new instance of the <see cref="WindowsPicture"/> class.</summary>
    /// <param name="import">The shareable texture on the import device.</param>
    /// <param name="drawn">The draw device's reference to the same texture.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <param name="format">The pixel format.</param>
    internal WindowsPicture(GpuTextureState import, GpuTextureState drawn, uint width, uint height, GpuFormat format)
    {
        Import = import;
        Drawn = drawn;
        Width = width;
        Height = height;
        Format = format;
    }

    /// <summary>Gets the shareable texture on the import device, which the main thread copies into.</summary>
    internal GpuTextureState Import { get; }

    /// <summary>Gets the draw device's reference to the same texture, which the frames thread draws.</summary>
    internal GpuTextureState Drawn { get; }

    /// <summary>Gets the pixel width.</summary>
    internal uint Width { get; }

    /// <summary>Gets the pixel height.</summary>
    internal uint Height { get; }

    /// <summary>Gets the pixel format.</summary>
    internal GpuFormat Format { get; }
}
