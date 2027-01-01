// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Settings;
using Denice.Desktop.Startup;

namespace Denice.Desktop;

/// <summary>
/// Registers the shared desktop core's services: the one desktop run, which is also the browser's frame and audio sink,
/// its frames thread and that thread's wait, the browser mixer and its core, where every OS's audio redirection records its
/// failures, the one CEF browser with its runtime, cache folder, view and contained audio sink, its application page's
/// readiness, the Diagnostics module's calls into its page and the browser's Diagnostics over both,
/// the crash of Chromium's graphics a diagnostics script asks of it and its matching wait (the graphics' Diagnostics), the orb's display stack (IOrbDisplay) and its waiting showings, the orb's cameras (IOrbCameras) and the main camera they play, and the announcements and reporter of Chromium's
/// graphics process (the OS's exit signal, IProcessExits, is the OS's own), the one reader of the OS's Reduce Motion
/// setting (the setting and its change signal, IReduceMotionSetting, are the OS's own),
/// the CEF library loader, the hold that keeps what a run whose browser did not close still retains undisposed at
/// shutdown, the page speech of a desktop with none, and the redirection's trace and its probe. The desktop's settings are a plain
/// list (<see cref="DesktopSettings.Declarations"/>) that Runtime declares; they are not registered. Each per-OS
/// PlatformServices.Register calls it, beside the OS's own window (IDesktopWindow), frames thread priority
/// (IDisplayThreadPriority), encoder (IVideoEncoder), mixer output
/// (IMixerOutput), CEF host (IChromiumHost), audio redirection
/// (IBrowserAudioRedirection) and page speech (IPageSpeech).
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
        Native.Registration.Register(r);
        r.Shared<DesktopRun>(_ => new DesktopRun());
        r.Shared<IPlatformDesktop>(l => l.Get<DesktopRun>());
        r.Shared<IPlatformBrowserFrameSink>(l => l.Get<DesktopRun>());
        r.Shared<IPlatformBrowserAudioSink>(l => l.Get<DesktopRun>());
        r.Shared<IFrameRunner>(_ => new FrameThread());
        r.Shared<IThreadWait>(_ => new KernelThreadWait());
        r.Shared<MixerCore>(_ => new MixerCore());
        r.Shared<IMixer>(l => l.Get<MixerCore>());
        r.Shared<IRedirectionFailures>(_ => new RedirectionFailures());
        r.Shared<BrowserMixer>(_ => new BrowserMixer());
        r.Shared<IPlatformBrowser>(_ => new CefPlatformBrowser());
        r.Shared<ApplicationPageWatch>(_ => new ApplicationPageWatch());
        r.Shared<PageModuleCalls>(_ => new PageModuleCalls());
        r.Shared<IBrowserDiagnostics>(_ => new BrowserDiagnostics());
        r.Shared<IChromiumRuntime>(_ => new CefChromiumRuntime());
        r.Shared<IBrowserCachePath>(_ => new BrowserCachePath());
        r.Shared<IBrowserView>(_ => new CefBrowserView());
        r.Shared<GraphicsCrashRequests>(_ => new GraphicsCrashRequests());
        r.Shared<GraphicsLosses>(_ => new GraphicsLosses());
        r.Shared<IGraphicsCrashTrigger>(_ => new GraphicsCrashTrigger());
        r.Shared<IGraphicsDiagnostics>(_ => new GraphicsDiagnostics());
        r.Shared<GraphicsAnnouncements>(_ => new GraphicsAnnouncements());
        r.Shared<GraphicsProcessReporter>(_ => new GraphicsProcessReporter());
        r.Shared<ContainedAudioSinkMaker>(_ => state => new ContainedAudioSink(state));
        r.Shared<NoPageSpeech>(_ => new NoPageSpeech());
        r.Shared<MotionPreference>(_ => new MotionPreference());
        r.Shared<OrbStack>(_ => new OrbStack());
        r.Shared<IOrbDisplay>(_ => new OrbDisplay());
        r.Shared<MainCamera>(_ => new MainCamera());
        r.Shared<IOrbCameras>(_ => new OrbCameras());
        r.Shared<IRedirectionProbe>(_ => new NoRedirectionProbe());
        r.Shared<IAudioTrace>(_ => new AudioTrace());
        r.Add<IShutdownHold>(new DesktopShutdownHold());

        Startup.Registration.Register(r);
    }
}
