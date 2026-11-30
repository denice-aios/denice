// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The Windows part of the one CEF browser: the deployed libcef.dll and D3D11 shared-texture frames; the shared CEF
/// settings and switches apply unchanged. Every Chromium output stream and page speech is redirected into the browser
/// mixer (<see cref="WindowsBrowserAudioRedirection"/>); no speech extension is loaded.
/// </summary>
internal sealed partial class WindowsChromiumHost : IChromiumHost
{
    private WindowsChromiumHost()
    {
    }

    /// <inheritdoc />
    public void LoadRuntime()
    {
        string nativeLibrary = CefRuntimeLocator.FindLibrary() ?? throw new InvalidOperationException("The CEF native library was not deployed.");
        nint nativeHandle = NativeLibrary.Load(nativeLibrary);
        NativeLibrary.SetDllImportResolver(typeof(CefRuntime).Assembly, (name, assembly, path) => string.Equals(name, "libcef", StringComparison.Ordinal) ? nativeHandle : nint.Zero);
    }

    /// <inheritdoc />
    public void ConfigureSettings(CefSettings settings)
    {
        // The shared CEF settings apply unchanged on this platform.
    }

    /// <inheritdoc />
    public void ConfigureCommandLine(CefCommandLine commandLine)
    {
        // The shared Chromium switches apply unchanged on this platform.
    }

    /// <inheritdoc />
    public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info) =>
        ChromiumFrames.ForwardSharedTexture(sink, type, info);

    /// <summary>Creates the Windows browser whose audio and page speech go through the given mixer.</summary>
    /// <param name="mixer">The browser mixer; the desktop starts it before the browser starts and disposes it after CEF shutdown.</param>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateBrowser(BrowserMixer mixer) =>
        CefPlatformBrowser.Create(new WindowsChromiumHost(), NoPageSpeech.Instance, RedirectedBrowserAudio.Create(mixer, WindowsBrowserAudioRedirection.Create()));
}
