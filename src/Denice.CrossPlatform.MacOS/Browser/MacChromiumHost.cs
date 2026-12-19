// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.CrossPlatform.MacOS.Native.Hardware.Desktop;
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
    internal const string Helper = HelperApp + "/Contents/MacOS/Denice Helper";

    /// <summary>The browser helper's base app in a macOS version folder: CEF's main bundle (see ConfigureSettings).</summary>
    private const string HelperApp = "CEF/Denice Helper.app";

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

        // WORKAROUND, removed by #181, "Denice.app per version" (Tim, 2026-12-05: "keep the work around and file a
        // GitHub issue to implment the new design and layout"): CEF's main bundle is the browser helper's base app. A page
        // process finds the browser through a Mach port named after its main bundle's identifier
        // (<id>.MachPortRendezvousServer.<pid>); the versioned entry runs outside any app, so without this the browser and
        // its processes name it differently and every page process ends at start ("bootstrap_look_up ... Unknown service
        // name", measured 2026-12-05). With it, Chromium starts every process from the base app (Denice Helper), not
        // the variant apps, because the browser itself is not inside an app.
        settings.MainBundlePath = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), HelperApp);
    }

    /// <inheritdoc />
    public void ConfigureCommandLine(CefCommandLine commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);
        commandLine.AppendSwitch("use-mock-keychain");
    }

    /// <inheritdoc />
    public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        ChromiumFrames.Forward(sink, type, info, ServiceLookup.Get<IMetalWindow>().BorrowFrame(info));
    }
}
