// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Xilium.CefGlue;

namespace Denice.Desktop.Browser;

/// <summary>
/// Loads the native CEF library at the path <see cref="CefRuntimeLocator"/> finds in the deployed payload (the framework on
/// macOS, libcef.dll on Windows, libcef.so on Linux) and resolves the CEF binding's <c>libcef</c> imports to it.
/// </summary>
internal sealed class CefRuntimeLoader : ICefRuntimeLoader
{
    // CEF cannot be unloaded while the process runs (its threads and static state live until exit): it is loaded once, on
    // first use, from where CefRuntimeLocator finds it, and its handle kept for the process here, in its owner; the
    // binding's imports resolve to it.
    private static readonly Lazy<nint> CefLibrary = new(() => NativeLibrary.Load(
        CefRuntimeLocator.FindLibrary() ?? throw new InvalidOperationException("The CEF native library was not deployed.")));

    /// <summary>
    /// Initializes a new instance of the <see cref="CefRuntimeLoader"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal CefRuntimeLoader()
    {
    }

    /// <inheritdoc />
    /// <remarks>
    /// Writes how long the load took to the run output as <c>browser load ms=&lt;elapsed&gt;</c>: the native library's load
    /// and the binding's. Started by the entry for the <c>gui</c> command, the library is already loaded (the entry
    /// preloads it, running its static initializers), so this finds that image; without the preload it includes the
    /// initializers. It is not an event of the start's timeline.
    /// </remarks>
    public void Load()
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        long started = clock.GetTimestamp();
        nint library = CefLibrary.Value;
        NativeLibrary.SetDllImportResolver(typeof(CefRuntime).Assembly, (name, assembly, path) => string.Equals(name, "libcef", StringComparison.Ordinal) ? library : nint.Zero);
        CefRuntime.Load();
        ServiceLookup.Get<IConsole>().WriteLine(string.Create(CultureInfo.InvariantCulture, $"browser load ms={clock.GetElapsedTime(started).TotalMilliseconds:F0}"));
    }

    /// <inheritdoc />
    public void CopyAudioPlanes(nint data, int channels, int frames, Span<float> planar)
    {
        ArgumentOutOfRangeException.ThrowIfZero(data);
        ArgumentOutOfRangeException.ThrowIfNegative(channels);
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        if (planar.Length < channels * frames)
        {
            throw new ArgumentException("The planar buffer holds fewer samples than the packet.", nameof(planar));
        }

        float[] plane = new float[frames];
        for (int channel = 0; channel < channels; channel++)
        {
            Marshal.Copy(Marshal.ReadIntPtr(data, channel * nint.Size), plane, 0, frames);
            plane.CopyTo(planar.Slice(channel * frames, frames));
        }
    }
}
