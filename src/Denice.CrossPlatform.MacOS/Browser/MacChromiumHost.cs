// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The macOS part of the one CEF browser: the deployed Chromium Embedded Framework, the CEF application protocol on
/// DENICE's NSApplication, the mock keychain, and IOSurface frames. Every Chromium output stream and page speech is
/// redirected into the browser mixer (<see cref="MacAudioRedirection"/>); no speech extension is loaded.
/// </summary>
internal sealed class MacChromiumHost : IChromiumHost
{
    private MacChromiumHost()
    {
    }

    /// <inheritdoc />
    public void LoadRuntime()
    {
        string nativeLibrary = CefRuntimeLocator.FindLibrary() ?? throw new InvalidOperationException("The CEF native library was not deployed.");
        nint nativeHandle = NativeLibrary.Load(nativeLibrary);
        NativeLibrary.SetDllImportResolver(typeof(CefRuntime).Assembly, (name, assembly, path) => string.Equals(name, "libcef", StringComparison.Ordinal) ? nativeHandle : nint.Zero);
    }

    /// <inheritdoc />
    public void ConfigureSettings(CefSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Desktop.MacApplication.AttachCefProtocol();
        settings.FrameworkDirPath = CefRuntimeLocator.GetFrameworkDirPath();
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

    /// <summary>Creates the macOS browser whose audio and page speech go through the given mixer.</summary>
    /// <param name="mixer">The browser mixer, created by <paramref name="redirection"/>; the desktop starts it before the browser starts and disposes it after CEF shutdown.</param>
    /// <param name="redirection">The redirection whose Core Audio cycle the mixer's output renders.</param>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateBrowser(BrowserMixer mixer, MacAudioRedirection redirection) =>
        CefPlatformBrowser.Create(new MacChromiumHost(), NoPageSpeech.Instance, RedirectedBrowserAudio.Create(mixer, redirection));

    /// <summary>Creates the macOS browser with Chromium's own audio output, for fixtures that measure no audio.</summary>
    /// <returns>The browser capability.</returns>
    internal static IPlatformBrowser CreateBrowser() => CefPlatformBrowser.Create(new MacChromiumHost(), NoPageSpeech.Instance, null);
}
