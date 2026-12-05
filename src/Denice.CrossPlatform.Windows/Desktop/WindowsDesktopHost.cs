// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Recording;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SkiaSharp;

namespace Denice.CrossPlatform.Windows.Desktop;

/// <summary>
/// What Windows supplies to the shared desktop run: the Win32 window with its D3D11 and ANGLE compositor
/// (<see cref="WindowsDesktopWindow"/>), the Media Foundation encoder on the compositor's device
/// (<see cref="WindowsVideoEncoder"/>), and the CEF browser over its <see cref="WindowsChromiumHost"/> with its browser mixer. Page speech travels with the
/// redirected audio, so there is no speech service.
/// </summary>
internal sealed class WindowsDesktopHost : IDesktopHost
{
    private readonly BrowserMixer _audio;
    private readonly BrowserGpuCopyTermination _termination;

    private WindowsDesktopHost(BrowserMixer audio, BrowserGpuCopyTermination termination)
    {
        _audio = audio;
        _termination = termination;
        Browser = WindowsChromiumHost.CreateBrowser(audio);
    }

    /// <inheritdoc />
    public IPlatformBrowser Browser { get; }

    /// <inheritdoc />
    public IPageSpeech Speech => ServiceLookup.Get<NoPageSpeech>();

    /// <inheritdoc />
    public IDesktopWindow OpenWindow(int width, int height, CallbackFailures graphics, TimeSpan browserGpuCopyTimeout, TimeProvider clock) =>
        WindowsDesktopWindow.Create(width, height, graphics, browserGpuCopyTimeout, _termination, clock);

    /// <inheritdoc />
    public IVideoEncoder CreateEncoder(IDesktopWindow window, string path, SKSizeI size, TimeProvider clock)
    {
        WindowsDesktopWindow opened = window as WindowsDesktopWindow ?? throw new ArgumentException("The encoder records the window this host opened.", nameof(window));
        return WindowsVideoEncoder.Create(path, opened.Device, (uint)size.Width, (uint)size.Height, clock, () => opened.Presentation);
    }

    /// <inheritdoc />
    public void StartAudio(TimeProvider clock) => _audio.Start(clock);

    /// <inheritdoc />
    public void ReleaseAudio() => _audio.Dispose();

    /// <inheritdoc />
    public void PlaySound(HostSound sound) => ServiceLookup.Get<MixerCore>().PlaySound(sound);

    /// <summary>Creates the host whose browser audio plays on the system's default render endpoint.</summary>
    /// <param name="termination">Ends the process when a borrowed browser GPU frame cannot be completed safely.</param>
    /// <returns>The host.</returns>
    internal static IDesktopHost Create(BrowserGpuCopyTermination termination) => Create(termination, WindowsBrowserAudio.Create());

    /// <summary>Creates the host on a given browser mixer, whose output the run starts.</summary>
    /// <param name="termination">Ends the process when a borrowed browser GPU frame cannot be completed safely.</param>
    /// <param name="audio">The stopped browser mixer.</param>
    /// <returns>The host.</returns>
    internal static IDesktopHost Create(BrowserGpuCopyTermination termination, BrowserMixer audio)
    {
        ArgumentNullException.ThrowIfNull(termination);
        ArgumentNullException.ThrowIfNull(audio);
        return new WindowsDesktopHost(audio, termination);
    }
}
