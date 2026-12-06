// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Tests;

/// <summary>One decoded video frame as its brightness: one byte per pixel, row after row with no padding.</summary>
internal sealed class LumaFrame
{
    private readonly byte[] _luma;

    /// <summary>Initializes a new instance of the <see cref="LumaFrame"/> class.</summary>
    /// <param name="width">The frame's pixel width.</param>
    /// <param name="height">The frame's pixel height.</param>
    /// <param name="luma">At least <paramref name="width"/> × <paramref name="height"/> brightness bytes; the rest is ignored.</param>
    internal LumaFrame(int width, int height, byte[] luma)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(luma);
        if (luma.Length < checked(width * height))
        {
            throw new ArgumentException("The frame holds fewer brightness bytes than its pixels.", nameof(luma));
        }

        Width = width;
        Height = height;
        _luma = luma;
    }

    /// <summary>Gets the frame's pixel width.</summary>
    internal int Width { get; }

    /// <summary>Gets the frame's pixel height.</summary>
    internal int Height { get; }

    /// <summary>Gets a pixel's brightness.</summary>
    /// <param name="x">The column.</param>
    /// <param name="y">The row.</param>
    /// <returns>The brightness, 0 to 255.</returns>
    internal byte At(int x, int y) => _luma[(y * Width) + x];
}
