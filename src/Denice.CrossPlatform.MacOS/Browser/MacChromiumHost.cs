// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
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

    /// <summary>
    /// Initializes a new instance of the <see cref="MacChromiumHost"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    /// <param name="processPath">The browser's own executable, CEF's subprocess path.</param>
    internal MacChromiumHost(string? processPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(processPath);
        _processPath = processPath;
    }

    /// <inheritdoc />
    public void ConfigureSettings(CefSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ServiceLookup.Get<IAppKitApplication>().AttachCefProtocol();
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
}
