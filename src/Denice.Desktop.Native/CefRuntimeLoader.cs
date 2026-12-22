// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Xilium.CefGlue;

namespace Denice.Desktop.Native;

/// <summary>
/// The <see cref="ICefRuntimeLoader"/> owner: loads the deployed libcef by the path its caller finds, binds the CEF binding's
/// <c>libcef</c> imports to it, makes the browser's render handler (<see cref="CefPaintHandler"/>), and reads the memory
/// CEF lends its audio handler (<see cref="CefPlanarAudioHandler"/>) and its DevTools observer (<see cref="CefDevToolsResults"/>). It is <c>internal</c>, made only in the assembly's Register method and handed out
/// only as its interface.
/// </summary>
internal sealed class CefRuntimeLoader : ICefRuntimeLoader
{
    // The loaded libcef, kept for the process like the other owners' library handles: the CEF binding's imports resolve to
    // it for as long as the process runs, so it is never freed. An instance field of the process's one owner (a shared
    // service), because its path is known only at Load and a mutable static is DN0024's.
    private nint _libcef;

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
        _libcef = NativeLibrary.Load(library);
        NativeLibrary.SetDllImportResolver(typeof(CefRuntime).Assembly, (name, assembly, path) => string.Equals(name, "libcef", StringComparison.Ordinal) ? _libcef : nint.Zero);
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

    /// <inheritdoc />
    public CefDevToolsMessageObserver CreateDevToolsObserver(Action<int, bool, string> answered)
    {
        ArgumentNullException.ThrowIfNull(answered);
        return new CefDevToolsResults(answered);
    }

    /// <summary>Copies one UTF-8 JSON message CEF lends for the call only into a string; an empty one is <c>{}</c>.</summary>
    /// <param name="message">CEF's borrowed bytes.</param>
    /// <param name="size">Their length.</param>
    /// <returns>The message.</returns>
    internal static string CopyUtf8(nint message, int size) =>
        message == nint.Zero || size <= 0 ? "{}" : Marshal.PtrToStringUTF8(message, size);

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
