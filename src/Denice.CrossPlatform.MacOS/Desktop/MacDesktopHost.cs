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

    private MacDesktopHost(MacAudioRedirection redirection, BrowserMixer audio)
    {
        if (MacAudioDiagnostics.Probe is { } diagnostics)
        {
            AudioTrace.Use(diagnostics);
        }

        _audio = audio;
        Browser = MacChromiumHost.CreateBrowser(audio, redirection);
    }

    /// <inheritdoc />
    public IPlatformBrowser Browser { get; }

    /// <inheritdoc />
    public IPageSpeech Speech => NoPageSpeech.Instance;

    /// <inheritdoc />
    public IDesktopWindow OpenWindow(int width, int height, ICallbackFailures graphics, TimeSpan browserGpuCopyTimeout, TimeProvider clock) =>
        MacGpuWindow.Create(CocoaEventLoop.Create());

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
    internal static IDesktopHost Create()
    {
        MacAudioRedirection redirection = MacAudioRedirection.Create();
        return new MacDesktopHost(redirection, redirection.CreateMixer());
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
        return new MacDesktopHost(redirection, redirection.CreateMixer(createOutput));
    }
}
