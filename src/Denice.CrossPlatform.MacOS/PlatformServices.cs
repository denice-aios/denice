// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Desktop;
using Denice.CrossPlatform.MacOS.Posix;
using Denice.CrossPlatform.MacOS.Recording;
using Denice.CrossPlatform.Posix;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform;

/// <summary>
/// Registers macOS's platform services: its file system and system information, the shared desktop core's services, and
/// the macOS window, encoder, mixer output, browser host and audio redirection the desktop gets from the lookup, with the
/// native (with its hardware adapters) and POSIX assemblies' own registrations (Tim's "keep-platformservices": PlatformServices.Register
/// replaces PlatformServices.Create()). <c>Denice.Engine</c>'s Register method is the one caller (DN0029), so the type
/// is <c>internal</c> with an <c>InternalsVisibleTo</c> grant.
/// </summary>
public static class PlatformServices
{
    /// <summary>
    /// Registers macOS's platform services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    public static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<IPosixVariant>(_ => new MacPosixVariant());
        Posix.Registration.Register(r);
        r.Shared<IPlatformSystem>(_ => new PosixSystem());
        MacOS.Native.Registration.Register(r);
        global::Denice.Desktop.Registration.Register(r);

        // The desktop's window and its H.264/AAC encoder.
        r.Shared<MacGpuWindow>(_ => new MacGpuWindow());
        r.Shared<IDesktopWindow>(l => l.Get<MacGpuWindow>());
        r.Shared<IWindowFrames>(l => l.Get<MacGpuWindow>());
        r.Shared<IVideoEncoder>(_ => new MacVideoEncoder());
        r.Shared<RecordedAudioMaker>(_ => state => new RecordedAudio(state));

        // The browser: CEF's macOS host and no page speech service, since page speech travels with the redirected audio.
        r.Shared<IChromiumHost>(_ => new MacChromiumHost());
        r.Shared<IProcessExits>(_ => new MacProcessExits());
        r.Shared<IPageSpeech>(l => l.Get<NoPageSpeech>());

        // The OS's Reduce Motion setting and its change notification, which the orb follows.
        r.Shared<IReduceMotionSetting>(_ => new MacReduceMotion());

        // The frames thread's priority, the level macOS gives user-interactive work, and the latency-critical activity that
        // keeps macOS from napping the process while its frames play.
        r.Shared<IDisplayThreadPriority>(_ => new MacDisplayThreadPriority());
        r.Shared<ILatencyCriticalActivity>(_ => new MacLatencyCriticalActivity());

        // The browser audio: Chromium's HAL output units and page speech redirected into the mixer, which plays on the
        // default output device on the Core Audio cycle every redirected stream reads. A normal run's audio diagnostics
        // probe observes nothing.
        r.Shared<ICoreAudioProbe>(_ => new NoCoreAudioProbe());
        r.Shared<CoreAudioCycle>(_ => new CoreAudioCycle());
        r.Shared<AudioOutputRedirection>(_ => new AudioOutputRedirection());
        r.Shared<SpeechRedirection>(_ => new SpeechRedirection());
        r.Shared<IBrowserAudioRedirection>(_ => new MacAudioRedirection());
        r.Shared<IMixerOutput>(_ => new MacMixerOutput());
        r.Shared<IRedirectedSource>(_ => new RedirectedStreamSource());
        r.Shared<ConverterInputMaker>(_ => converter => new ConverterInput(converter));
    }
}
