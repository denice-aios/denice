// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The macOS part of the one CEF browser: the Chromium Embedded Framework's location, the browser's own executable as
/// CEF's subprocess path, the CEF application protocol on DENICE's NSApplication, the mock keychain, and IOSurface
/// frames. Every Chromium output stream and page speech is redirected into the browser mixer
/// (<see cref="MacAudioRedirection"/>); no speech extension is loaded.
/// </summary>
internal sealed class MacChromiumHost : IChromiumHost
{
    private readonly string _processPath;

    private MacChromiumHost(string? processPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(processPath);
        _processPath = processPath;
    }

    /// <inheritdoc />
    public void ConfigureSettings(CefSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AppKitApplication.AttachCefProtocol();
        settings.FrameworkDirPath = CefRuntimeLocator.GetFrameworkDirPath();

        // Unset, CEF on macOS derives the subprocess path from the app bundle around the executable
        // (<bundle>/Contents/Frameworks/<name> Helper.app) and CHECK-fails inside CefInitialize when there is none, even in
        // single-process mode (libcef/common/util_mac.mm, OverrideChildProcessPath). Denice's versioned entry and a local
        // build both run outside any bundle, so the browser names its own executable, as CEF does by default on Windows
        // and Linux; single-process Chromium starts no subprocess from it.
        settings.BrowserSubprocessPath = _processPath;
    }

    /// <inheritdoc />
    public void ConfigureCommandLine(CefCommandLine commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        commandLine.AppendSwitch("use-mock-keychain");

        // Single-process runs Chromium's audio service in process, but MediaDevicesManager binds the service's DeviceNotifier
        // whenever this feature is enabled; that notifier's destructor runs after the browser SystemMonitor is gone and
        // crashes CEF shutdown once a page has selected an output device. Disabling the feature keeps device monitoring
        // on the browser SystemMonitor (approved for macOS: document-2053ad5f…, revision 9248c6e9…).
        commandLine.AppendSwitch("disable-features", "AudioServiceOutOfProcess");
    }

    /// <inheritdoc />
    public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info) =>
        ChromiumFrames.ForwardSharedTexture(sink, type, info);

    /// <summary>Creates the macOS part of the browser, for a caller that decorates it (a test adds its own switches).</summary>
    /// <returns>The host.</returns>
    internal static IChromiumHost CreateHost() => new MacChromiumHost(ServiceLookup.Get<IEnvironment>().GetProcessPath());

    /// <summary>Creates the macOS browser whose audio and page speech go through the given mixer.</summary>
    /// <param name="mixer">The browser mixer, created by <paramref name="redirection"/>; the desktop starts it before the browser starts and disposes it after CEF shutdown.</param>
    /// <param name="redirection">The redirection whose Core Audio cycle the mixer's output renders.</param>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateBrowser(BrowserMixer mixer, MacAudioRedirection redirection) => CreateBrowser(CreateHost(), mixer, redirection);

    /// <summary>Creates the macOS browser over a host from <see cref="CreateHost"/>, its audio and page speech through the given mixer.</summary>
    /// <param name="host">The host, as created or decorated.</param>
    /// <param name="mixer">The browser mixer, created by <paramref name="redirection"/>; the desktop starts it before the browser starts and disposes it after CEF shutdown.</param>
    /// <param name="redirection">The redirection whose Core Audio cycle the mixer's output renders.</param>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateBrowser(IChromiumHost host, BrowserMixer mixer, MacAudioRedirection redirection) =>
        CefPlatformBrowser.Create(host, ServiceLookup.Get<NoPageSpeech>(), RedirectedBrowserAudio.Create(mixer, redirection));

    /// <summary>Creates the macOS browser with Chromium's own audio output, for fixtures that measure no audio.</summary>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateBrowser() => CreateBrowser(CreateHost());

    /// <summary>Creates the macOS browser over a host from <see cref="CreateHost"/> with Chromium's own audio output.</summary>
    /// <param name="host">The host, as created or decorated.</param>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateBrowser(IChromiumHost host) => CefPlatformBrowser.Create(host, ServiceLookup.Get<NoPageSpeech>(), null);
}
