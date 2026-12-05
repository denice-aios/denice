// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;

namespace Denice.Desktop;

/// <summary>
/// Registers the shared desktop core's services: the one desktop run, which is also the browser's frame and audio sink,
/// its frames thread, the browser mixer's core, the CEF library loader, the page speech of a desktop with none, and the
/// redirection's trace probe. Each per-OS PlatformServices.Register calls it, beside the OS's own desktop host.
/// </summary>
internal static class Registration
{
    /// <summary>
    /// Registers this assembly's services.
    /// </summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<DesktopRun>(_ => new DesktopRun());
        r.Shared<IPlatformDesktop>(l => l.Get<DesktopRun>());
        r.Shared<IPlatformBrowserFrameSink>(l => l.Get<DesktopRun>());
        r.Shared<IPlatformBrowserAudioSink>(l => l.Get<DesktopRun>());
        r.Shared<IFrameRunner>(_ => new FrameThread());
        r.Shared<MixerCore>(_ => new MixerCore());
        r.Shared<ICefRuntimeLoader>(_ => new CefRuntimeLoader());
        r.Shared<NoPageSpeech>(_ => new NoPageSpeech());
        r.Shared<IRedirectionProbe>(_ => new NoRedirectionProbe());
    }
}
