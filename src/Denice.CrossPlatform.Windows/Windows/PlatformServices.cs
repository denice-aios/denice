// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;
using Denice.CrossPlatform.Windows.Recording;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform;

/// <summary>
/// Registers Windows's platform services: its file system and system information (Tim's "keep-platformservices":
/// PlatformServices.Register replaces PlatformServices.Create()), the Windows native owners and hardware adapters (the
/// native assembly's own <c>Registration.Register</c>), the shared desktop core's services, and what Windows supplies to them: the
/// window, the encoder (and where the native release keeper reports a callback native code will not let go of), the mixer output, the redirected streams' mixing, the CEF host, the browser audio redirection and
/// its parts, and the page speech of a desktop whose speech travels with the redirected audio. <c>Denice.Engine</c>'s
/// Register method is the one caller (DN0029), so the type is <c>internal</c> with an <c>InternalsVisibleTo</c> grant.
/// </summary>
public static class PlatformServices
{
    /// <summary>
    /// Registers Windows's platform services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        Windows.Native.Registration.Register(r);
        global::Denice.Desktop.Registration.Register(r);
        r.Shared<IPlatformFileSystem>(_ => new WindowsFileSystem());
        r.Shared<IPlatformSystem>(_ => new WindowsSystem());

        // The browser audio redirection: the clients and sources the redirected imports make, how their streams are mixed,
        // the client probe (none in production), and the mixer's output on the default render endpoint.
        r.Shared<IWindowsRedirectionProbe>(_ => new WindowsRedirectionProbe());
        r.Shared<RedirectedClientMaker>(_ => device => new WasapiRedirectedClient(device));
        r.Shared<WaveOutSourceMaker>(_ => (channels, bits) => new WaveOutSource(channels, bits));
        r.Shared<IRedirectedSource>(_ => new WindowsRedirectedMixing());
        r.Shared<IMixerOutput>(_ => new WasapiMixerOutput());
        r.Shared<IBrowserAudioRedirection>(_ => new WindowsBrowserAudioRedirection());

        // The browser's Windows host; page speech travels with the redirected audio.
        r.Shared<IChromiumHost>(_ => new WindowsChromiumHost());
        r.Shared<IProcessExits>(_ => new WindowsProcessExits());
        r.Shared<WindowsReduceMotion>(_ => new WindowsReduceMotion());
        r.Shared<IReduceMotionSetting>(l => l.Get<WindowsReduceMotion>());
        r.Shared<IPageSpeech>(l => l.Get<NoPageSpeech>());

        // The desktop: the window, with what ends the process when a borrowed browser GPU frame cannot be completed safely,
        // and the encoder with its Media Foundation session.
        r.Shared<IBrowserGpuCopyTermination>(_ => new BrowserGpuCopyTermination());
        r.Shared<WindowsDesktopWindow>(_ => new WindowsDesktopWindow());
        r.Shared<IDesktopWindow>(l => l.Get<WindowsDesktopWindow>());
        r.Shared<IWindowFrames>(l => l.Get<WindowsDesktopWindow>());
        r.Shared<IMfNative>(_ => new MfNative());
        r.Shared<MediaSessionMaker>(l => l.Get<IMfNative>().OpenSession);
        r.Shared<IVideoEncoder>(_ => new WindowsVideoEncoder());

        // Where the native release keeper reports a callback native code will not let go of.
        r.Shared<NativeReleaseFailureRecorder>(_ => new NativeReleaseFailureRecorder());
        r.Shared<INativeReleaseFailures>(l => l.Get<NativeReleaseFailureRecorder>());
    }
}
