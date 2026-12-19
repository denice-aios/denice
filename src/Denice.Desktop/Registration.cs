// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Settings;

namespace Denice.Desktop;

/// <summary>
/// Registers the shared desktop core's services: the one desktop run, which is also the browser's frame and audio sink,
/// its frames thread, the browser mixer and its core, the one CEF browser with its runtime, view and contained audio sink,
/// the crash of Chromium's graphics a diagnostics script asks of it, the orb's display stack (IOrbDisplay) and its waiting showings, the orb's cameras (IOrbCameras) and the main camera they play, and the announcements and reporter of Chromium's
/// graphics process (the OS's exit signal, IProcessExits, is the OS's own), the one reader of the OS's Reduce Motion
/// setting (the setting and its change signal, IReduceMotionSetting, are the OS's own),
/// the CEF library loader, the page speech of a desktop with none, the redirection's trace probe, and the desktop's
/// settings (browser.profile, browser.debugPort, browser.gpuCopyTimeoutSeconds, webengine.gpuProcess, recording.size, the orb's orb.zoom, the boot settings boot.logo and boot.flipTo, and the run settings run.record, run.duration, run.diagnosticsScript). Each per-OS
/// PlatformServices.Register calls it, beside the OS's own window (IDesktopWindow), encoder (IVideoEncoder), mixer output
/// (IMixerOutput), redirected-source mixing (IRedirectedSource), CEF host (IChromiumHost), audio redirection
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
        r.Shared<DesktopRun>(_ => new DesktopRun());
        r.Shared<IPlatformDesktop>(l => l.Get<DesktopRun>());
        r.Shared<IPlatformBrowserFrameSink>(l => l.Get<DesktopRun>());
        r.Shared<IPlatformBrowserAudioSink>(l => l.Get<DesktopRun>());
        r.Shared<IFrameRunner>(_ => new FrameThread());
        r.Shared<MixerCore>(_ => new MixerCore());
        r.Shared<IMixer>(l => l.Get<MixerCore>());
        r.Shared<BrowserMixer>(_ => new BrowserMixer());
        r.Shared<IPlatformBrowser>(_ => new CefPlatformBrowser());
        r.Shared<IChromiumRuntime>(_ => new CefChromiumRuntime());
        r.Shared<IBrowserView>(_ => new CefBrowserView());
        r.Shared<GraphicsCrashRequests>(_ => new GraphicsCrashRequests());
        r.Shared<GraphicsLosses>(_ => new GraphicsLosses());
        r.Shared<IGraphicsCrashTrigger>(_ => new GraphicsCrashTrigger());
        r.Shared<GraphicsAnnouncements>(_ => new GraphicsAnnouncements());
        r.Shared<GraphicsProcessReporter>(_ => new GraphicsProcessReporter());
        r.Shared<ContainedAudioSinkMaker>(_ => state => new ContainedAudioSink(state));
        r.Shared<ICefRuntimeLoader>(_ => new CefRuntimeLoader());
        r.Shared<NoPageSpeech>(_ => new NoPageSpeech());
        r.Shared<MotionPreference>(_ => new MotionPreference());
        r.Shared<OrbStack>(_ => new OrbStack());
        r.Shared<IOrbDisplay>(_ => new OrbDisplay());
        r.Shared<MainCamera>(_ => new MainCamera());
        r.Shared<IOrbCameras>(_ => new OrbCameras());
        r.Shared<IRedirectionProbe>(_ => new NoRedirectionProbe());
        r.Add<ISettingDeclarations>(new DesktopSettingDeclarations());
    }
}
