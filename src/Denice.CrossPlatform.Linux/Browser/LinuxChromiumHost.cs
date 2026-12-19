// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The Linux part of the one CEF browser: ANGLE's EGL backend and borrowed DMA-BUF planes. Every
/// Chromium PulseAudio and ALSA playback stream is redirected into the browser mixer
/// (<see cref="LinuxBrowserAudioRedirection"/>). With page speech started (only when a speech engine is available,
/// linux-speech-route), the browser loads the bundled speech extension and its speech plays through the same mixer;
/// without it no extension is loaded and pages have no voices, as in Chromium's normal Linux build.
/// </summary>
internal sealed class LinuxChromiumHost : IChromiumHost
{
    /// <summary>The browser helper's path in a Linux version folder (<c>browser.helper.linux</c>).</summary>
    internal const string Helper = "CEF/denice-browser-helper";

    /// <summary>Initializes a new instance of the <see cref="LinuxChromiumHost"/> class; made only in
    /// <see cref="Registration.Register"/>.</summary>
    internal LinuxChromiumHost()
    {
    }

    /// <inheritdoc />
    public string BrowserHelper => Helper;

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
    }

    /// <inheritdoc />
    public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (info.PlaneCount is < 1 or > 4 || info.Planes.Length < info.PlaneCount)
        {
            throw new InvalidOperationException("CEF supplied an invalid DMA-BUF plane count.");
        }

        Span<DmaBufferPlane> planes = stackalloc DmaBufferPlane[info.PlaneCount];
        for (int index = 0; index < planes.Length; index++)
        {
            CefAcceleratedPaintNativePixmapPlane plane = info.Planes[index];
            planes[index] = new DmaBufferPlane(plane.FileDescriptor, plane.Stride, plane.Offset, plane.Size);
        }

        ChromiumFrames.Forward(sink, type, info, new LinuxBrowserFrame(new DmaBuffer(planes, info.Modifier)));
    }
}
