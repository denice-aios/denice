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
/// (<see cref="WindowsVideoEncoder"/>), and the CEF browser over its <see cref="WindowsChromiumHost"/> with its browser
/// mixer. Page speech travels with the redirected audio, so there is no speech service. It holds nothing: the browser, the
/// browser mixer and the makers of the window and the encoder are registered in Windows's <c>PlatformServices.Register</c>,
/// and each is fetched from the lookup where it is used.
/// </summary>
internal sealed class WindowsDesktopHost : IDesktopHost
{
    /// <summary>Initializes a new instance of the <see cref="WindowsDesktopHost"/> class.</summary>
    internal WindowsDesktopHost()
    {
    }

    /// <inheritdoc />
    public IPlatformBrowser Browser => ServiceLookup.Get<IPlatformBrowser>();

    /// <inheritdoc />
    public IPageSpeech Speech => NoPageSpeech.Instance;

    /// <inheritdoc />
    /// <remarks>The window measures its deadlines on the lookup's clock, so <paramref name="clock"/> is not used.</remarks>
    public IDesktopWindow OpenWindow(int width, int height, ICallbackFailures graphics, TimeSpan browserGpuCopyTimeout, TimeProvider clock) =>
        ServiceLookup.Get<DesktopWindowMaker>()(width, height, graphics, browserGpuCopyTimeout);

    /// <inheritdoc />
    /// <remarks>The encoder schedules on the lookup's clock, so <paramref name="clock"/> is not used.</remarks>
    public IVideoEncoder CreateEncoder(IDesktopWindow window, string path, SKSizeI size, TimeProvider clock)
    {
        WindowsDesktopWindow opened = window as WindowsDesktopWindow ?? throw new ArgumentException("The encoder records the window this host opened.", nameof(window));
        WindowsGpuContext gpu = opened.Gpu;
        return ServiceLookup.Get<VideoEncoderMaker>()(path, gpu.Device, (uint)size.Width, (uint)size.Height, () => gpu.Presentation);
    }

    /// <inheritdoc />
    public void StartAudio(TimeProvider clock) => ServiceLookup.Get<BrowserMixer>().Start(clock);

    /// <inheritdoc />
    public void ReleaseAudio() => ServiceLookup.Get<BrowserMixer>().Dispose();

    /// <inheritdoc />
    public void PlaySound(HostSound sound) => ServiceLookup.Get<BrowserMixer>().Core.PlaySound(sound);
}
