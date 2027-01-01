// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The COM shapes of the browser-audio redirection and the mixer's output, over the COM runtime owner
/// (<see cref="ComShapes"/>): strings and formats copied into CoTaskMem, a lent format read, and a real COM object wrapped.
/// </summary>
internal interface IComShapes
{
    /// <summary>Copies a string into CoTaskMem, zero-terminated, as GetId returns it.</summary>
    /// <param name="text">The string.</param>
    /// <returns>The CoTaskMem copy.</returns>
    nint TaskString(string text);

    /// <summary>Writes a WAVEFORMATEXTENSIBLE into CoTaskMem.</summary>
    /// <param name="rate">The rate.</param>
    /// <param name="channels">The channels.</param>
    /// <param name="bits">The bits per sample.</param>
    /// <param name="floating">Whether the samples are IEEE float.</param>
    /// <returns>The CoTaskMem format.</returns>
    nint TaskFormat(int rate, int channels, int bits, bool floating);

    /// <summary>Reads the WAVEFORMATEX a native caller lends for one call.</summary>
    /// <param name="format">The format; never zero.</param>
    /// <returns>The format.</returns>
    WaveFormat ReadFormat(nint format);

    /// <summary>Wraps a real COM object and releases the caller's reference to it, leaving the wrapper's own.</summary>
    /// <typeparam name="T">The generated COM interface.</typeparam>
    /// <param name="pointer">The object.</param>
    /// <returns>The wrapper.</returns>
    T Take<T>(nint pointer)
        where T : class;
}
