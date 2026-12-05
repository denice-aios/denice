// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native;
using Denice.CrossPlatform.Windows.Recording;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform;

/// <summary>
/// Registers Windows's platform services: its file system, system information and desktop (Tim's "keep-platformservices":
/// PlatformServices.Register replaces PlatformServices.Create()), with the Windows native owners and hardware adapters
/// (each assembly's own <c>Registration.Register</c>), the browser and its audio redirection and output, and the makers of
/// the desktop window, the encoder and their parts. <c>Denice.Engine</c>'s Register method is the one caller (DN0029), so
/// the type is <c>internal</c> with an <c>InternalsVisibleTo</c> grant.
/// </summary>
internal static class PlatformServices
{
    /// <summary>
    /// Registers Windows's platform services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        Windows.Native.Registration.Register(r);
        Windows.Hardware.Registration.Register(r);
        r.Shared<IPlatformFileSystem>(_ => new WindowsFileSystem());
        r.Shared<IPlatformSystem>(_ => new WindowsSystem());

        // The browser audio redirection: libcef.dll's activation and wave-out targets, the clients and sources they make,
        // the probe (none in production), and the mixer's output on the default render endpoint.
        r.Shared<IComActivationTarget>(_ => new RedirectionActivation());
        r.Shared<IWaveOutTarget>(_ => new WaveOutRedirection());
        r.Shared<IWindowsRedirectionProbe>(_ => new WindowsRedirectionProbe());
        r.Shared<RedirectedClientMaker>(_ => device => new WasapiRedirectedClient(device));
        r.Shared<WaveOutSourceMaker>(_ => (channels, bits, completion) => new WaveOutSource(channels, bits, completion));
        r.Shared<DeviceEnumeratorMaker>(_ => WasapiMixerOutput.CreateSystemEnumerator);
        r.Each<IMixerOutput>(_ => new WasapiMixerOutput());
        r.Shared<IBrowserAudioRedirection>(_ => new WindowsBrowserAudioRedirection());

        // The browser: its Windows host and its stopped mixer, whose output the run starts.
        r.Shared<IChromiumHost>(_ => new WindowsChromiumHost());
        r.Shared<BrowserMixer>(_ => BrowserMixer.Create((_, _) => ServiceLookup.Get<IMixerOutput>()));
        r.Shared<IPlatformBrowser>(l => CefPlatformBrowser.Create(
            l.Get<IChromiumHost>(),
            NoPageSpeech.Instance,
            RedirectedBrowserAudio.Create(l.Get<BrowserMixer>(), l.Get<IBrowserAudioRedirection>())));

        // The desktop: the window class's procedure, the window, and the encoder with its session and audio input.
        r.Shared<WindowProcedure>(_ => new WindowProcedure());
        r.Shared<DesktopWindowMaker>(_ => (width, height, graphics, copyTimeout) => new WindowsDesktopWindow(width, height, graphics, copyTimeout));
        r.Shared<MediaSessionMaker>(_ => MfNative.OpenSession);
        r.Shared<AudioInputMaker>(_ => (write, end) => new WindowsAudioInput(write, end));
        r.Shared<VideoEncoderMaker>(_ => (path, device, width, height, presentation) =>
            WindowsVideoEncoder.Start(new WindowsVideoEncoder(presentation, width, height), path, device));
        r.Shared<IDesktopHost>(_ => new WindowsDesktopHost());
        r.Shared<IPlatformDesktop>(l => DesktopRun.Create(l.Get<IDesktopHost>()));
    }
}
