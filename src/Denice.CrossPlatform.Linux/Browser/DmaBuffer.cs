// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>A callback-borrowed Linux native pixmap from CEF: its DMA-BUF planes and DRM format modifier. Consumers
/// finish native reads before the paint callback returns and never close its descriptors.</summary>
internal sealed class DmaBuffer
{
    private readonly DmaBufferPlane[] _planes;

    /// <summary>Initializes a new instance of the <see cref="DmaBuffer"/> class.</summary>
    /// <param name="planes">One to four borrowed planes.</param>
    /// <param name="modifier">The DRM format modifier.</param>
    internal DmaBuffer(ReadOnlySpan<DmaBufferPlane> planes, ulong modifier)
    {
        if (planes.IsEmpty || planes.Length > 4)
        {
            throw new ArgumentException("One to four planes are required.", nameof(planes));
        }

        _planes = planes.ToArray();
        Modifier = modifier;
    }

    /// <summary>Gets the callback-borrowed native pixmap descriptors.</summary>
    internal ReadOnlySpan<DmaBufferPlane> Planes => _planes;

    /// <summary>Gets the DRM format modifier for the native pixmap.</summary>
    internal ulong Modifier { get; }
}
