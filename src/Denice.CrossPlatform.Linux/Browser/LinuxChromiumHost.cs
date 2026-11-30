// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The Linux part of the one CEF browser: the deployed libcef.so, ANGLE's EGL backend, and borrowed DMA-BUF planes. Every
/// Chromium PulseAudio and ALSA playback stream is redirected into the browser mixer
/// (<see cref="LinuxBrowserAudioRedirection"/>). With page speech started (only when a speech engine is available,
/// linux-speech-route), the browser loads the bundled speech extension and its speech plays through the same mixer;
/// without it no extension is loaded and pages have no voices, as in Chromium's normal Linux build.
/// </summary>
internal sealed class LinuxChromiumHost : IChromiumHost
{
    private readonly IPageSpeech _speech;

    private LinuxChromiumHost(IPageSpeech speech) => _speech = speech;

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
        ArgumentNullException.ThrowIfNull(commandLine);

        // Shared-texture frames reach DENICE as DMA-BUFs, so Chromium's GPU code must import its own native pixmaps into
        // GL. With ANGLE's default GLX backend on X11 that import fails on the NVIDIA driver (GPU run 46190731822:
        // "OzoneImageBacking::ProduceSkiaGanesh failed to create GL representation", 0 frames); ANGLE's EGL backend
        // imports DMA-BUFs through EGL_EXT_image_dma_buf_import on NVIDIA and Mesa alike.
        commandLine.AppendSwitch("use-angle", "gl-egl");

#if DENICE_AUDIO_REDIRECTION_PROOF
        // Proof build only: Chromium's own Linux page speech runs only with this switch, left out when the speech extension
        // speaks instead, and the fixture's explicit-device case needs media permission granted without a prompt. Moves to
        // a proof IChromiumHost decorator in step 11 of the core layering.
        if (_speech.ExtensionDirectory is null)
        {
            commandLine.AppendSwitch("enable-speech-dispatcher");
        }

        commandLine.AppendSwitch("use-fake-ui-for-media-stream");
#endif
    }

    /// <inheritdoc />
    public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (info.PlaneCount is < 1 or > 4 || info.Planes.Length < info.PlaneCount)
        {
            throw new InvalidOperationException("CEF supplied an invalid DMA-BUF plane count.");
        }

        Span<BrowserGpuPlane> planes = stackalloc BrowserGpuPlane[info.PlaneCount];
        for (int index = 0; index < planes.Length; index++)
        {
            CefAcceleratedPaintNativePixmapPlane plane = info.Planes[index];
            planes[index] = new BrowserGpuPlane(plane.FileDescriptor, plane.Stride, plane.Offset, plane.Size);
        }

        var buffer = new BrowserGpuBuffer(planes, info.Modifier);
        ChromiumFrames.Forward(sink, type, info, in buffer);
    }

    /// <summary>Creates the Linux browser whose audio, and page speech when started, go through the given mixer.</summary>
    /// <param name="mixer">The browser mixer; the desktop starts it before the browser starts and disposes it after CEF shutdown.</param>
    /// <param name="speech">The page speech over the same mixer, or <see cref="NoPageSpeech"/>; its owner starts it before the browser starts and stops it after CEF shutdown.</param>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateBrowser(BrowserMixer mixer, IPageSpeech speech)
    {
        ArgumentNullException.ThrowIfNull(speech);
        return CefPlatformBrowser.Create(new LinuxChromiumHost(speech), speech, RedirectedBrowserAudio.Create(mixer, LinuxBrowserAudioRedirection.Create()));
    }

    /// <summary>Creates the Linux browser with Chromium's own audio output and no page speech, for fixtures that measure no audio.</summary>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateBrowser() => CefPlatformBrowser.Create(new LinuxChromiumHost(NoPageSpeech.Instance), NoPageSpeech.Instance, null);
}
