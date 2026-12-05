// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SkiaSharp;

namespace Denice.Desktop;

/// <summary>
/// What one OS supplies to the shared <see cref="DesktopRun"/>: its window, its video encoder over that window, its browser
/// with the browser audio mixer the host's own sounds play through, and its page speech. One class per OS (MacDesktopHost, WindowsDesktopHost,
/// LinuxDesktopHost), registered by that OS's PlatformServices.Register beside this assembly's Registration.Register.
/// </summary>
internal interface IDesktopHost
{
    /// <summary>Gets the embedded browser the run starts, pumps, closes and shuts down.</summary>
    IPlatformBrowser Browser { get; }

    /// <summary>Gets the page speech the run starts before the browser and stops after CEF shutdown.</summary>
    IPageSpeech Speech { get; }

    /// <summary>Opens the run's window and its GPU compositor.</summary>
    /// <param name="width">The scene's logical width, the window's initial size.</param>
    /// <param name="height">The scene's logical height, the window's initial size.</param>
    /// <param name="graphics">The run's graphics failures, which the window's own native callbacks record into.</param>
    /// <param name="browserGpuCopyTimeout">How long a borrowed browser GPU copy may stay pending (setting browser.gpuCopyTimeoutSeconds).</param>
    /// <param name="clock">The run's clock.</param>
    /// <returns>The window, disposed by the run once the browser has closed.</returns>
    IDesktopWindow OpenWindow(int width, int height, CallbackFailures graphics, TimeSpan browserGpuCopyTimeout, TimeProvider clock);

    /// <summary>Creates the OS's hardware video encoder, capturing the frames <paramref name="window"/> presents.</summary>
    /// <param name="window">The window this host opened for the run.</param>
    /// <param name="path">The MP4 destination, which must not already exist.</param>
    /// <param name="size">The encoder's even pixel size.</param>
    /// <param name="clock">The run's clock.</param>
    /// <returns>The encoder; it throws only <see cref="RecordingException"/>.</returns>
    IVideoEncoder CreateEncoder(IDesktopWindow window, string path, SKSizeI size, TimeProvider clock);

    /// <summary>Starts the browser audio mixer's output, returning after its first cycle; called before the browser starts.</summary>
    /// <param name="clock">The run's clock.</param>
    void StartAudio(TimeProvider clock);

    /// <summary>Stops and releases the mixer's output; called only after CEF shutdown, when no Chromium stream can reach it.</summary>
    void ReleaseAudio();

    /// <summary>Plays one of the host's own sounds through the mixer, into the speakers and the recording.</summary>
    /// <param name="sound">The sound.</param>
    void PlaySound(HostSound sound);
}
