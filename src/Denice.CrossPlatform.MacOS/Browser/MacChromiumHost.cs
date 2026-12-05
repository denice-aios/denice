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
    /// <remarks>
    /// <para>
    /// <c>AudioServiceOutOfProcess</c>: single-process runs Chromium's audio service in process, but MediaDevicesManager
    /// binds the service's DeviceNotifier whenever this feature is enabled; that notifier's destructor runs after the
    /// browser SystemMonitor is gone and crashes CEF shutdown once a page has selected an output device. Disabling the
    /// feature keeps device monitoring on the browser SystemMonitor (approved for macOS: document-2053ad5f…, revision
    /// 9248c6e9…).
    /// </para>
    /// <para>
    /// <c>SkiaGraphite</c> (on by default only on Apple, gpu/config/gpu_finch_features.cc): with Graphite, closing the
    /// browser destroys its GPU output surface without waiting for the frame copies still on the GPU
    /// (~SkiaOutputSurfaceImplOnGpu waits only with Ganesh, <c>submit(GrSyncCpu::kYes)</c>). Those copies then finish
    /// during CefShutdown's in-process GPU thread teardown, after the GPU scheduler is freed, and crash (exit 139,
    /// FrameSinkVideoCapturerImpl → ~GmbVideoFramePoolContext → gpu::Scheduler). Ganesh, as on Windows and Linux, finishes
    /// them while the browser closes (Tim: "Okay fix it.").
    /// </para>
    /// </remarks>
    public IReadOnlyList<string> DisabledFeatures { get; } = ["AudioServiceOutOfProcess", "SkiaGraphite"];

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
    }

    /// <inheritdoc />
    public void ForwardFrame(IPlatformBrowserFrameSink sink, CefPaintElementType type, CefAcceleratedPaintInfo info) =>
        ChromiumFrames.ForwardSharedTexture(sink, type, info);
}
