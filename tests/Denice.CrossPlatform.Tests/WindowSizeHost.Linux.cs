// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A real OS host that keeps the pixel size of the run's window when the recording's encoder is created over it, so a
/// fixture checks the recording against the window the OS really gave (maximized, or whatever the window manager chose)
/// instead of the size the run asked for. Every call goes to the real host.
/// </summary>
/// <param name="host">The OS's real host.</param>
internal sealed class WindowSizeHost(IDesktopHost host) : IDesktopHost
{
    /// <inheritdoc />
    public IPlatformBrowser Browser => host.Browser;

    /// <inheritdoc />
    public IPageSpeech Speech => host.Speech;

    /// <summary>Gets the window's pixel size when the recording's encoder was created, or null when none was.</summary>
    internal SKSizeI? RecordedWindowSize { get; private set; }

    /// <inheritdoc />
    public IDesktopWindow OpenWindow(int width, int height, ICallbackFailures graphics, TimeSpan browserGpuCopyTimeout, TimeProvider clock) =>
        host.OpenWindow(width, height, graphics, browserGpuCopyTimeout, clock);

    /// <inheritdoc />
    public IVideoEncoder CreateEncoder(IDesktopWindow window, string path, SKSizeI size, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(window);
        RecordedWindowSize = window.PixelSize;
        return host.CreateEncoder(window, path, size, clock);
    }

    /// <inheritdoc />
    public void StartAudio(TimeProvider clock) => host.StartAudio(clock);

    /// <inheritdoc />
    public void ReleaseAudio() => host.ReleaseAudio();

    /// <inheritdoc />
    public void PlaySound(HostSound sound) => host.PlaySound(sound);
}
