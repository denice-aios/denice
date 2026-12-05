// Copyright (c) Denice.ai. All rights reserved.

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
/// <see cref="MacChromiumHost"/> with its browser mixer. Each is registered and got from the lookup where it is used, so a
/// test swaps any of them there. Page speech travels with the redirected audio, so there is no speech service.
/// </summary>
internal sealed class MacDesktopHost : IDesktopHost
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MacDesktopHost"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal MacDesktopHost()
    {
    }

    /// <inheritdoc />
    public IPlatformBrowser Browser => ServiceLookup.Get<IPlatformBrowser>();

    /// <inheritdoc />
    public IPageSpeech Speech => NoPageSpeech.Instance;

    /// <inheritdoc />
    public IDesktopWindow OpenWindow(int width, int height, ICallbackFailures graphics, TimeSpan browserGpuCopyTimeout, TimeProvider clock)
    {
        // Before any window or CEF: on a Mac whose graphics Chromium's Metal renderer refuses, CEF would end the process
        // with SIGTRAP, so the run ends here with the reason instead.
        BrowserGraphicsCheck.EnsureSupported();
        ServiceLookup.Get<IAppKitApplication>().Start();
        return ServiceLookup.Get<MacGpuWindowMaker>()();
    }

    /// <inheritdoc />
    public IVideoEncoder CreateEncoder(IDesktopWindow window, string path, SKSizeI size, TimeProvider clock)
    {
        MacGpuWindow opened = window as MacGpuWindow ?? throw new ArgumentException("The encoder captures the window this host opened.", nameof(window));
        return ServiceLookup.Get<MacVideoEncoderMaker>()(path, size.Width, size.Height, opened.CopyRecordingFrame);
    }

    /// <inheritdoc />
    public void StartAudio(TimeProvider clock) => ServiceLookup.Get<BrowserMixer>().Start(clock);

    /// <inheritdoc />
    public void PlaySound(HostSound sound) => ServiceLookup.Get<BrowserMixer>().Core.PlaySound(sound);

    /// <inheritdoc />
    public void ReleaseAudio()
    {
        BrowserMixer audio = ServiceLookup.Get<BrowserMixer>();
        ServiceLookup.Get<ICoreAudioProbe>().Report(audio.Core);
        audio.Dispose();
    }
}
