// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The Windows browser-audio redirection (<see cref="WindowsAudioRedirection"/>): libcef.dll's WASAPI enumerator, SAPI
/// voice and wave-out imports lead into the shared <see cref="BrowserMixer"/>, played on the default render endpoint by a
/// <see cref="WasapiMixerOutput"/>.
/// </summary>
internal sealed class WindowsBrowserAudioRedirection : IBrowserAudioRedirection
{
    private WindowsBrowserAudioRedirection()
    {
    }

    /// <summary>
    /// Gets no open streams: Windows keeps no count of Chromium's redirected COM clients, whose last release COM decides,
    /// so no stream is reported open after CEF shutdown (as before the browser moved into Denice.Desktop).
    /// </summary>
    public int OpenStreams => 0;

    /// <inheritdoc />
    public void Install(MixerCore core, TimeProvider clock) => WindowsAudioRedirection.Install(core, clock);

    /// <summary>Creates the redirection.</summary>
    /// <returns>The redirection.</returns>
    internal static IBrowserAudioRedirection Create() => new WindowsBrowserAudioRedirection();
}
