// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.MacOS.Browser;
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

    private MacDesktopHost(IChromiumHost chromium, MacAudioRedirection redirection, BrowserMixer audio, Action ensureGraphicsSupported)
    {
        _audio = audio;
        _ensureGraphicsSupported = ensureGraphicsSupported;
        Browser = MacChromiumHost.CreateBrowser(chromium, audio, redirection);
    }

    /// <inheritdoc />
    public IPlatformBrowser Browser { get; }

    /// <inheritdoc />
    public IPageSpeech Speech => NoPageSpeech.Instance;

    /// <inheritdoc />
    public IDesktopWindow OpenWindow(int width, int height, ICallbackFailures graphics, TimeSpan browserGpuCopyTimeout, TimeProvider clock)
    {
        // Before any window or CEF: on a Mac whose graphics Chromium's Metal renderer refuses, CEF would end the process
        // with SIGTRAP, so the run ends here with the reason instead.
        _ensureGraphicsSupported();
        return MacGpuWindow.Create(CocoaEventLoop.Create());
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
    public void ReleaseAudio()
    {
        MacAudioDiagnostics.Probe?.Report(_audio.Core);
        _audio.Dispose();
    }

    /// <summary>Creates the host whose browser audio plays on the default output device.</summary>
    /// <returns>The host.</returns>
    /// <remarks>
    /// The browser graphics check reads the machine model through the macOS system-information owner and the GPU through
    /// the Metal probe. A method cannot take the container's <see cref="Abstractions.Contracts.IPlatformSystem"/> as a
    /// parameter (DN0031), so the host gets its own instance of the same one owner class, which holds no state.
    /// </remarks>
    internal static IDesktopHost Create() => Create(MacChromiumHost.CreateHost(), Graphics().EnsureSupported, null);

    /// <summary>
    /// Creates the host whose browser audio mixer plays through the given output, such as one that pulls the mixer like a
    /// device without reaching one.
    /// </summary>
    /// <param name="createOutput">Creates the mixer's output for the Core Audio cycle the redirected streams read.</param>
    /// <returns>The host.</returns>
    internal static IDesktopHost Create(Func<CoreAudioCycle, IMixerOutput> createOutput)
    {
        ArgumentNullException.ThrowIfNull(createOutput);
        return Create(MacChromiumHost.CreateHost(), Graphics().EnsureSupported, createOutput);
    }

    /// <summary>
    /// Creates the host over a browser host from <see cref="MacChromiumHost.CreateHost"/>, as created or decorated, with the
    /// graphics check that host's renderer needs: the product host needs Chromium's Metal renderer
    /// (<see cref="BrowserGraphicsCheck"/>); a host that renders another way (a test's software renderer) brings its own.
    /// </summary>
    /// <param name="chromium">The browser host.</param>
    /// <param name="ensureGraphicsSupported">Throws, before any window or CEF, when this Mac's graphics cannot run that host's renderer.</param>
    /// <param name="createOutput">Creates the mixer's output for the Core Audio cycle the redirected streams read, or null for the default output device.</param>
    /// <returns>The host.</returns>
    internal static IDesktopHost Create(IChromiumHost chromium, Action ensureGraphicsSupported, Func<CoreAudioCycle, IMixerOutput>? createOutput)
    {
        ArgumentNullException.ThrowIfNull(chromium);
        ArgumentNullException.ThrowIfNull(ensureGraphicsSupported);
        MacAudioRedirection redirection = MacAudioRedirection.Create();
        return new MacDesktopHost(chromium, redirection, createOutput is null ? redirection.CreateMixer() : redirection.CreateMixer(createOutput), ensureGraphicsSupported);
    }

    private static BrowserGraphicsCheck Graphics() => new(Posix.PosixSystem.Create(), Hardware.Desktop.MetalRendererProbe.Create());
}
