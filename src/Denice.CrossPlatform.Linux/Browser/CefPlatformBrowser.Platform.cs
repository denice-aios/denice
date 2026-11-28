// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Browser;

/// <summary>
/// Configures the stock Linux CEF runtime and forwards borrowed DMA-BUF planes. Every Chromium PulseAudio and ALSA playback
/// stream is redirected into the browser audio mixer, whose mixed output is the browser's sole audio channel, played by
/// the mixer and handed to the audio sink given to Start on the main thread. The desktop owns the mixer's lifetime: it
/// starts it before Start and disposes it after Shutdown. CEF's own audio capture is not used.
/// </summary>
internal sealed partial class CefPlatformBrowser
{
    private LinuxBrowserAudioMixer? mixer;
    private IPlatformBrowserAudioSink? audioSink;

    /// <summary>Creates the platform browser service whose audio goes through the given mixer.</summary>
    /// <param name="mixer">The browser audio mixer; the desktop starts it before Start and disposes it after Shutdown.</param>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser Create(LinuxBrowserAudioMixer mixer)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        return new CefPlatformBrowser { mixer = mixer };
    }

    private static partial CefAudioHandler? CreateAudioHandler(State owner, IPlatformBrowserAudioSink sink) => null;

    private static partial void ConfigurePlatform(CefSettings settings)
    {
        // The shared CEF settings and switches apply unchanged on this platform.
    }

    private static partial void ConfigureCommandLine(CefCommandLine commandLine)
    {
        // Shared-texture frames reach DENICE as DMA-BUFs, so Chromium's GPU code must import its own native pixmaps into
        // GL. With ANGLE's default GLX backend on X11 that import fails on the NVIDIA driver (GPU run 46190731822:
        // "OzoneImageBacking::ProduceSkiaGanesh failed to create GL representation", 0 frames); ANGLE's EGL backend
        // imports DMA-BUFs through EGL_EXT_image_dma_buf_import on NVIDIA and Mesa alike.
        commandLine.AppendSwitch("use-angle", "gl-egl");
#if DENICE_AUDIO_REDIRECTION_PROOF
        // Proof build only: Chromium's Linux page speech runs only with this switch, and the fixture's explicit-device
        // case needs media permission granted without a prompt.
        commandLine.AppendSwitch("enable-speech-dispatcher");
        commandLine.AppendSwitch("use-fake-ui-for-media-stream");
#endif
    }

    private static partial void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info)
    {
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
        ForwardBuffer(sink, type, info, in buffer);
    }

    partial void StartAudio(IPlatformBrowserAudioSink audio)
    {
        // A browser created without a mixer (Create(), used only by fixtures that measure no audio) keeps Chromium's own
        // output. Otherwise this runs after CefRuntime.Load and before Initialize, so no stream exists before the redirection.
        if (mixer is null)
        {
            return;
        }

        if (!mixer.IsStarted)
        {
            throw new InvalidOperationException("The browser audio mixer must start before the browser.");
        }

        LinuxAudioRedirection.Install(mixer.Core);
        audioSink = audio;
    }

    partial void PumpAudio()
    {
        if (audioSink is not null)
        {
            mixer!.Core.DrainTo(audioSink);
        }
    }

    partial void FinishAudio()
    {
        if (audioSink is null)
        {
            return;
        }

        // CEF has closed its streams by now; a stream still held would mean Chromium audio outlived CEF.
        if (PulseRedirection.OpenStreams != 0 || AlsaRedirection.OpenStreams != 0)
        {
            mixer!.Core.Fail($"{PulseRedirection.OpenStreams} PulseAudio and {AlsaRedirection.OpenStreams} ALSA redirected browser streams were still open after CEF shutdown.");
        }

        mixer!.Core.DrainTo(audioSink);
        audioSink.OnAudioStopped();
    }
}
