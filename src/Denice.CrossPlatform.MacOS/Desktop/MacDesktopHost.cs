// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Native;
using Denice.CrossPlatform.MacOS.Recording;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SkiaSharp;

namespace Denice.CrossPlatform.MacOS.Desktop;

/// <summary>
/// What macOS supplies to the shared desktop run: the Cocoa application and Metal window (<see cref="MacGpuWindow"/>), the
/// AVFoundation encoder over that window's presented frames (<see cref="MacVideoEncoder"/>), and the CEF browser over its
/// <see cref="MacChromiumHost"/> with its browser mixer. Page speech travels with the redirected audio, so there is no
/// speech service.
/// </summary>
internal sealed class MacDesktopHost : IDesktopHost
{
    private readonly BrowserMixer _audio;
    private readonly Action _ensureGraphicsSupported;

    /// <summary>Initializes a new instance of the <see cref="MacDesktopHost"/> class whose browser audio plays on the default output device.</summary>
    /// <param name="system">The container's system information, which the browser graphics check reads the machine model from.</param>
    internal MacDesktopHost(IPlatformSystem system)
        : this(MacChromiumHost.CreateHost(), new BrowserGraphicsCheck(system, Hardware.Desktop.MetalRendererProbe.Create()).EnsureSupported, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="MacDesktopHost"/> class whose browser audio mixer plays through the given
    /// output, such as one that pulls the mixer like a device without reaching one.
    /// </summary>
    /// <param name="system">The container's system information, which the browser graphics check reads the machine model from.</param>
    /// <param name="createOutput">Creates the mixer's output for the Core Audio cycle the redirected streams read.</param>
    internal MacDesktopHost(IPlatformSystem system, Func<CoreAudioCycle, IMixerOutput> createOutput)
        : this(MacChromiumHost.CreateHost(), new BrowserGraphicsCheck(system, Hardware.Desktop.MetalRendererProbe.Create()).EnsureSupported, createOutput ?? throw new ArgumentNullException(nameof(createOutput)))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="MacDesktopHost"/> class over a browser host from
    /// <see cref="MacChromiumHost.CreateHost"/>, as created or decorated, with the graphics check that host's renderer needs:
    /// the product host needs Chromium's Metal renderer (<see cref="BrowserGraphicsCheck"/>); a host that renders another way
    /// (a test's software renderer) brings its own.
    /// </summary>
    /// <param name="chromium">The browser host.</param>
    /// <param name="ensureGraphicsSupported">Throws, before any window or CEF, when this Mac's graphics cannot run that host's renderer.</param>
    /// <param name="createOutput">Creates the mixer's output for the Core Audio cycle the redirected streams read, or null for the default output device.</param>
    internal MacDesktopHost(IChromiumHost chromium, Action ensureGraphicsSupported, Func<CoreAudioCycle, IMixerOutput>? createOutput)
    {
        ArgumentNullException.ThrowIfNull(chromium);
        ArgumentNullException.ThrowIfNull(ensureGraphicsSupported);
        MacAudioRedirection redirection = MacAudioRedirection.Create();
        BrowserMixer audio = createOutput is null ? redirection.CreateMixer() : redirection.CreateMixer(createOutput);
        _audio = audio;
        _ensureGraphicsSupported = ensureGraphicsSupported;
        Browser = MacChromiumHost.CreateBrowser(chromium, audio, redirection);
    }

    /// <inheritdoc />
    public IPlatformBrowser Browser { get; }

    /// <inheritdoc />
    public IPageSpeech Speech => ServiceLookup.Get<NoPageSpeech>();

    /// <inheritdoc />
    public IDesktopWindow OpenWindow(int width, int height, CallbackFailures graphics, TimeSpan browserGpuCopyTimeout, TimeProvider clock)
    {
        // Before any window or CEF: on a Mac whose graphics Chromium's Metal renderer refuses, CEF would end the process
        // with SIGTRAP, so the run ends here with the reason instead.
        _ensureGraphicsSupported();
        return MacGpuWindow.Create(AppKitApplication.Create());
    }

    /// <inheritdoc />
    public IVideoEncoder CreateEncoder(IDesktopWindow window, string path, SKSizeI size, TimeProvider clock)
    {
        MacGpuWindow opened = window as MacGpuWindow ?? throw new ArgumentException("The encoder captures the window this host opened.", nameof(window));
        return MacVideoEncoder.Create(path, size.Width, size.Height, opened.CopyRecordingFrame);
    }

    /// <inheritdoc />
    public void StartAudio(TimeProvider clock) => _audio.Start(clock);

    /// <inheritdoc />
    public void PlaySound(HostSound sound) => ServiceLookup.Get<MixerCore>().PlaySound(sound);

    /// <inheritdoc />
    public void ReleaseAudio()
    {
        MacAudioDiagnostics.Probe?.Report(ServiceLookup.Get<MixerCore>());
        _audio.Dispose();
    }
}
