// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Linux.Native.Hardware.Desktop;
using Denice.CrossPlatform.Linux.Native.Hardware.Recording;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// Registers the Linux native owners: the X11 display, DENICE's own PulseAudio client and its browser-redirection side,
/// the ALSA playback PCM and its browser-redirection side, libc's image family, libc's openat and lseek (the recording
/// file's creation), and the exit signal of a watched process (pidfd, the shared desktop core's IProcessExits); and the hardware owners: the
/// EGL/GLES/Skia GPU, the packaged GStreamer runtime and the CUDA driver, with the recording's skip of the AAC encoder's
/// start delay in the finished file. The Linux platform services call it.
/// </summary>
public static class Registration
{
    /// <summary>
    /// Registers this assembly's services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IX11Display>(_ => new X11Display());
        r.Shared<IX11Window>(_ => new X11Window());
        r.Shared<IX11Settings>(_ => new X11Settings());
        r.Shared<IPulseAudio>(_ => new PulseAudio());
        r.Shared<IPulseClient>(_ => new PulseClient());
        r.Shared<IPulseRedirectionHost>(_ => new PulseAudio());
        r.Shared<IPulseEngineCalls>(_ => new PulseAudio());
        r.Shared<IAlsaPcm>(_ => new AlsaPcm());
        r.Shared<IAlsaRedirectionHost>(_ => new AlsaPcm());
        r.Shared<IImagePatcher>(_ => new LinuxImagePatcher());
        r.Shared<ILibcFileCalls>(_ => new LibcFileCalls());
        r.Shared<IProcessExits>(_ => new LinuxProcessExits());
        r.Shared<IEglGraphics>(_ => new EglGraphics());
        r.Shared<IGstMedia>(_ => new GstMedia());
        r.Shared<ICudaDriver>(_ => new CudaDriver());
        r.Shared<ICudaCapture>(_ => new CudaCapture());
        r.Shared<IGstRecorder>(_ => new GstRecorder());
        r.Shared<AudioPrimingSkip>(_ => Mp4AudioPriming.Skip);
    }
}
