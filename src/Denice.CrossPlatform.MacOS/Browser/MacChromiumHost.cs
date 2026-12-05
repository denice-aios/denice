// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The macOS part of the one CEF browser: the Chromium Embedded Framework's location, the browser helper's base app, the
/// CEF application protocol on DENICE's NSApplication, the mock keychain, and IOSurface frames. Every Chromium output stream and page speech is redirected into the browser mixer
/// (<see cref="MacAudioRedirection"/>); no speech extension is loaded.
/// </summary>
internal sealed class MacChromiumHost : IChromiumHost
{
    /// <summary>
    /// The browser helper's base app program in a macOS version folder (<c>browser.helper.osx</c>). Chromium starts each
    /// process from the variant app beside it that the process needs (<c>Denice Helper (Renderer).app</c> for a page).
    /// </summary>
    internal const string Helper = "CEF/Denice Helper.app/Contents/MacOS/Denice Helper";

    /// <summary>
    /// Initializes a new instance of the <see cref="MacChromiumHost"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal MacChromiumHost()
    {
    }

    /// <inheritdoc />
    public string BrowserHelper => Helper;

    /// <inheritdoc />
    public void ConfigureSettings(CefSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ServiceLookup.Get<IAppKitApplication>().AttachCefProtocol();
        settings.FrameworkDirPath = CefRuntimeLocator.GetFrameworkDirPath();
    }

    /// <inheritdoc />
    public void ConfigureCommandLine(CefCommandLine commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        commandLine.AppendSwitch("use-mock-keychain");
    }

    /// <inheritdoc />
    public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info) =>
        ChromiumFrames.ForwardSharedTexture(sink, type, info);
}
