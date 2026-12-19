// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Xilium.CefGlue;

namespace Denice.Desktop.Native;

/// <summary>
/// The <see cref="ICefRuntimeLoader"/> owner: loads the deployed libcef by the path its caller finds, binds the CEF binding's
/// <c>libcef</c> imports to it, and reads the memory CEF lends its handlers (<see cref="CefPaintHandler"/>,
/// <see cref="CefPlanarAudioHandler"/>). It is <c>internal</c>, made only in the assembly's Register method and handed out
/// only as its interface.
/// </summary>
internal sealed class CefRuntimeLoader : ICefRuntimeLoader
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CefRuntimeLoader"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal CefRuntimeLoader()
    {
    }

    /// <inheritdoc />
    public void Load(string library)
    {
        ArgumentException.ThrowIfNullOrEmpty(library);
        nint nativeHandle = NativeLibrary.Load(library);
        NativeLibrary.SetDllImportResolver(typeof(CefRuntime).Assembly, (name, assembly, path) => string.Equals(name, "libcef", StringComparison.Ordinal) ? nativeHandle : nint.Zero);
        CefRuntime.Load();
    }

    /// <inheritdoc />
    public CefRenderHandler CreateRenderHandler(ICefPaintTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new CefPaintHandler(target);
    }

    /// <inheritdoc />
    public CefAudioHandler CreateAudioHandler(ICefAudioTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new CefPlanarAudioHandler(target);
    }

    /// <summary>Reads the BGRA pixel buffer CEF lends a CPU paint, for the length of the call.</summary>
    /// <param name="buffer">CEF's buffer.</param>
    /// <param name="width">The pixel width.</param>
    /// <param name="height">The pixel height.</param>
    /// <returns>The pixels.</returns>
    internal static unsafe ReadOnlySpan<byte> Pixels(nint buffer, int width, int height) =>
        buffer == nint.Zero ? ReadOnlySpan<byte>.Empty : new ReadOnlySpan<byte>((void*)buffer, checked(width * height * 4));

    /// <summary>
    /// Copies one audio packet CEF lends, one borrowed float pointer per channel and valid only during the call, into planar
    /// samples.
    /// </summary>
    /// <param name="data">CEF's per-channel pointers.</param>
    /// <param name="channels">The channels.</param>
    /// <param name="frames">The frames per channel.</param>
    /// <returns>Channel after channel, <paramref name="frames"/> samples each.</returns>
    internal static float[] CopyAudioPlanes(nint data, int channels, int frames)
    {
        ArgumentOutOfRangeException.ThrowIfZero(data);
        ArgumentOutOfRangeException.ThrowIfNegative(channels);
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        float[] planar = new float[channels * frames];
        for (int channel = 0; channel < channels; channel++)
        {
            Marshal.Copy(Marshal.ReadIntPtr(data, channel * nint.Size), planar, channel * frames, frames);
        }

        return planar;
    }
}
