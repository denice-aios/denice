// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Browser;
using Denice.CrossPlatform.Linux.Recording;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SkiaSharp;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// What Linux supplies to the shared desktop run: the X11 window with its EGL compositor (<see cref="LinuxDesktopWindow"/>),
/// the CUDA and GStreamer encoder over that window's presented texture (<see cref="LinuxVideoEncoder"/>), the CEF browser
/// over its <see cref="LinuxChromiumHost"/> with its browser mixer, and page speech when a speech engine is installed.
/// </summary>
internal sealed class LinuxDesktopHost : IDesktopHost
{
    private readonly BrowserMixer _audio;
    private readonly string _baseDirectory;

    private LinuxDesktopHost(IChromiumHost chromium, BrowserMixer audio, PageSpeech? speech, string baseDirectory)
    {
        _audio = audio;
        _baseDirectory = baseDirectory;
        Speech = speech ?? NoPageSpeech.Instance;
        Browser = LinuxChromiumHost.CreateBrowser(chromium, audio, Speech);
    }

    /// <inheritdoc />
    public IPlatformBrowser Browser { get; }

    /// <inheritdoc />
    public IPageSpeech Speech { get; }

    /// <inheritdoc />
    public IDesktopWindow OpenWindow(int width, int height, ICallbackFailures graphics, TimeSpan browserGpuCopyTimeout, TimeProvider clock) =>
        LinuxDesktopWindow.Create(width, height, graphics);

    /// <inheritdoc />
    public IVideoEncoder CreateEncoder(IDesktopWindow window, string path, SKSizeI size, TimeProvider clock)
    {
        LinuxDesktopWindow opened = window as LinuxDesktopWindow ?? throw new ArgumentException("The encoder records the window this host opened.", nameof(window));
        opened.StartRecording(size);
        return LinuxVideoEncoder.Create(opened.Graphics, _baseDirectory, path, size.Width, size.Height, opened.RecordedTexture);
    }

    /// <inheritdoc />
    public void StartAudio(TimeProvider clock) => _audio.Start(clock);

    /// <inheritdoc />
    public void ReleaseAudio() => _audio.Dispose();

    /// <summary>Creates the Linux desktop host.</summary>
    /// <param name="baseDirectory">The application's base directory, which holds the packaged media runtime the recorder loads.</param>
    /// <returns>The host with its browser and audio mixer.</returns>
    internal static IDesktopHost Create(string baseDirectory) => Create(baseDirectory, LinuxBrowserAudioMixer.Create());

    /// <summary>Creates the Linux desktop host on a given browser mixer, whose output the run starts.</summary>
    /// <param name="baseDirectory">The application's base directory, which holds the packaged media runtime the recorder loads.</param>
    /// <param name="audio">The stopped browser mixer.</param>
    /// <returns>The host with its browser and audio mixer.</returns>
    internal static IDesktopHost Create(string baseDirectory, BrowserMixer audio)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseDirectory);
        ArgumentNullException.ThrowIfNull(audio);
        return Create(baseDirectory, audio, CreateSpeech(baseDirectory, audio), LinuxChromiumHost.CreateHost());
    }

    /// <summary>Creates the Linux desktop host on a given browser mixer with the given page speech over that mixer.</summary>
    /// <param name="baseDirectory">The application's base directory, which holds the packaged media runtime the recorder loads.</param>
    /// <param name="audio">The stopped browser mixer.</param>
    /// <param name="speech">The page speech over <paramref name="audio"/>, which the run starts and stops, or null for none.</param>
    /// <returns>The host with its browser and audio mixer.</returns>
    internal static IDesktopHost Create(string baseDirectory, BrowserMixer audio, PageSpeech? speech) =>
        Create(baseDirectory, audio, speech, LinuxChromiumHost.CreateHost());

    /// <summary>
    /// Creates the Linux desktop host on a given browser mixer with the given page speech over that mixer, its browser over
    /// a host from <see cref="LinuxChromiumHost.CreateHost"/>, as created or decorated (a test adds its own switches).
    /// </summary>
    /// <param name="baseDirectory">The application's base directory, which holds the packaged media runtime the recorder loads.</param>
    /// <param name="audio">The stopped browser mixer.</param>
    /// <param name="speech">The page speech over <paramref name="audio"/>, which the run starts and stops, or null for none.</param>
    /// <param name="chromium">The browser host.</param>
    /// <returns>The host with its browser and audio mixer.</returns>
    internal static IDesktopHost Create(string baseDirectory, BrowserMixer audio, PageSpeech? speech, IChromiumHost chromium)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseDirectory);
        ArgumentNullException.ThrowIfNull(audio);
        ArgumentNullException.ThrowIfNull(chromium);
        return new LinuxDesktopHost(chromium, audio, speech, baseDirectory);
    }

    private static PageSpeech? CreateSpeech(string baseDirectory, BrowserMixer audio)
    {
        // Page speech exists only with a speech engine; none is shipped, so normal builds load no speech extension.
        if (LinuxSpeechEngines.Create() is not { } engine)
        {
            return null;
        }

        CrossPlatformAdapters adapters = CrossPlatformAdapters.Create();
        return new PageSpeech(engine, audio.Core, adapters.FileSystem, adapters.Random, baseDirectory);
    }
}
