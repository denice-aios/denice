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
    private readonly BrowserGraphicsCheck _graphics;
#if DENICE_AUDIO_DIAGNOSTICS
    private readonly MacAudioRedirection _redirection;
#endif

    private MacDesktopHost(MacAudioRedirection redirection, BrowserMixer audio, BrowserGraphicsCheck graphics)
    {
        _audio = audio;
        _graphics = graphics;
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

    /// <summary>Creates the host whose browser audio plays on the default output device.</summary>
    /// <returns>The host.</returns>
    /// <remarks>
    /// The browser graphics check reads the machine model through the macOS system-information owner and the GPU through
    /// the Metal probe. A method cannot take the container's <see cref="Abstractions.Contracts.IPlatformSystem"/> as a
    /// parameter (DN0031), so the host gets its own instance of the same one owner class, which holds no state.
    /// </remarks>
    internal static IDesktopHost Create()
    {
        MacAudioRedirection redirection = MacAudioRedirection.Create();
        return new MacDesktopHost(redirection, redirection.CreateMixer(), Graphics());
    }

    /// <summary>
    /// Creates the host whose browser audio mixer plays through the given output, such as one that pulls the mixer like a
    /// device without reaching one.
    /// </summary>
    /// <param name="createOutput">Creates the mixer's output for the Core Audio cycle the redirected streams read.</param>
    /// <returns>The host.</returns>
    internal static IDesktopHost Create(Func<CoreAudioCycle, IMixerOutput> createOutput)
    {
        MacAudioRedirection redirection = MacAudioRedirection.Create();
        return new MacDesktopHost(redirection, redirection.CreateMixer(createOutput), Graphics());
    }

    private static BrowserGraphicsCheck Graphics() => new(Posix.PosixSystem.Create(), Hardware.Desktop.MetalRendererProbe.Create());
}
