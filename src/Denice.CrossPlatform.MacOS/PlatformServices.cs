// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Posix;
using Denice.CrossPlatform.MacOS.Recording;
using Denice.CrossPlatform.Posix;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform;

/// <summary>
/// Registers macOS's platform services: its file system, system information and desktop, and every service the macOS
/// desktop, browser audio and recording get from the lookup, with the native and hardware assemblies' own registrations
/// (Tim's "keep-platformservices": PlatformServices.Register replaces PlatformServices.Create()). <c>Denice.Engine</c>'s
/// Register method is the one caller (DN0029), so the type is <c>internal</c> with an <c>InternalsVisibleTo</c> grant.
/// </summary>
internal static class PlatformServices
{
    /// <summary>
    /// Registers macOS's platform services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IPosixVariant>(_ => new MacPosixVariant());
        Posix.Registration.Register(r);
        r.Shared<IPlatformSystem>(_ => new PosixSystem());
        MacOS.Native.Registration.Register(r);
        MacOS.Hardware.Registration.Register(r);

        // The browser audio: Chromium's HAL output units and page speech redirected into the browser mixer, which plays on
        // the default output device on the Core Audio cycle every redirected stream reads. A normal run's audio diagnostics
        // probe observes nothing.
        r.Shared<ICoreAudioProbe>(_ => new NoCoreAudioProbe());
        r.Shared<CoreAudioCycle>(_ => new CoreAudioCycle());
        r.Shared<AudioOutputRedirection>(_ => new AudioOutputRedirection());
        r.Shared<SpeechRedirection>(_ => new SpeechRedirection());
        r.Shared<IBrowserAudioRedirection>(_ => new MacAudioRedirection());
        r.Shared<BrowserMixer>(_ => BrowserMixer.Create((_, _) => new MacMixerOutput()));
        r.Shared<RedirectedSourceMaker>(_ => stream => new RedirectedStreamSource(stream));
        r.Shared<ConverterInputMaker>(_ => converter => new ConverterInput(converter));

        r.Shared<IChromiumHost>(l => new MacChromiumHost(l.Get<IEnvironment>().GetProcessPath()));
        r.Shared<IPlatformBrowser>(l => CefPlatformBrowser.Create(l.Get<IChromiumHost>(), NoPageSpeech.Instance, RedirectedBrowserAudio.Create(l.Get<BrowserMixer>(), l.Get<IBrowserAudioRedirection>())));
        r.Shared<MacGpuWindowMaker>(_ => () => new MacGpuWindow());
        r.Shared<MacVideoEncoderMaker>(_ => (path, width, height, capture) => new MacVideoEncoder(path, width, height, capture));
        r.Shared<RecordedAudioMaker>(_ => state => new RecordedAudio(state));
        r.Shared<IDesktopHost>(_ => new MacDesktopHost());
        r.Shared<IPlatformDesktop>(l => DesktopRun.Create(l.Get<IDesktopHost>()));
    }
}
