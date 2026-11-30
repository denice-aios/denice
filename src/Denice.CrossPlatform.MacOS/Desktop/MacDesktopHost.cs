// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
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
    private readonly BrowserGraphicsCheck _graphics;
#if DENICE_AUDIO_DIAGNOSTICS
    private readonly MacAudioRedirection _redirection;
#endif

    /// <summary>Initializes a new instance of the <see cref="MacDesktopHost"/> class whose browser audio plays on the default output device.</summary>
    /// <param name="system">The container's system information, which the browser graphics check reads the machine model from.</param>
    internal MacDesktopHost(IPlatformSystem system)
        : this(MacAudioRedirection.Create(), system, null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="MacDesktopHost"/> class whose browser audio mixer plays through the given
    /// output, such as one that pulls the mixer like a device without reaching one.
    /// </summary>
    /// <param name="system">The container's system information, which the browser graphics check reads the machine model from.</param>
    /// <param name="createOutput">Creates the mixer's output for the Core Audio cycle the redirected streams read.</param>
    internal MacDesktopHost(IPlatformSystem system, Func<CoreAudioCycle, IMixerOutput> createOutput)
        : this(MacAudioRedirection.Create(), system, createOutput ?? throw new ArgumentNullException(nameof(createOutput)))
    {
    }

    private MacDesktopHost(MacAudioRedirection redirection, IPlatformSystem system, Func<CoreAudioCycle, IMixerOutput>? createOutput)
    {
        ArgumentNullException.ThrowIfNull(system);
        BrowserMixer audio = createOutput is null ? redirection.CreateMixer() : redirection.CreateMixer(createOutput);
        _audio = audio;
        _graphics = new BrowserGraphicsCheck(system, Hardware.Desktop.MetalRendererProbe.Create());
#if DENICE_AUDIO_DIAGNOSTICS
        _redirection = redirection;
#endif
        Browser = MacChromiumHost.CreateBrowser(audio, redirection);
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
        _graphics.EnsureSupported();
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
#if DENICE_AUDIO_DIAGNOSTICS
        // The diagnostics build (DeniceAudioDiagnostics) reports the browser audio after CEF shutdown.
        MixerCore core = _audio.Core;
        string mixer = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"cycles={core.Cycles}, last cycle frames={core.LastCycleFrames}, registered={core.RegisteredSources}, speech queued/mixed={core.SpeechFramesQueued}/{core.SpeechFramesMixed}, failure={core.Failure ?? "none"}");
        MacNative.LogProof(Native.ObjectiveCRuntime.Shared.NewString($"DENICE audio diagnostics after CefRuntime.Shutdown: {AudioOutputRedirection.Report}; speech: {SpeechRedirection.Report}; mixer: {mixer}; events: {AudioDiagnostics.Events}"));
        foreach (string line in _redirection.Cycle.DescribeCycles(0, long.MaxValue))
        {
            MacNative.LogProof(Native.ObjectiveCRuntime.Shared.NewString(line));
        }
#endif
        _audio.Dispose();
    }
}
