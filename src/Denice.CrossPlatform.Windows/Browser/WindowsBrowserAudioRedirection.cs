// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The Windows browser-audio redirection: libcef.dll's WASAPI enumerator, SAPI voice and wave-out imports, patched by the
/// native library's <see cref="ICefAudioImports"/>, lead through a <see cref="CefAudioSink"/> and a
/// <see cref="WaveOutRedirection"/> into the shared <see cref="BrowserMixer"/>, played on the default render endpoint by a
/// <see cref="WasapiMixerOutput"/>. It is registered once per process and patches libcef.dll at most once.
/// </summary>
internal sealed class WindowsBrowserAudioRedirection : IBrowserAudioRedirection
{
    private bool _installed;

    /// <summary>Initializes a new instance of the <see cref="WindowsBrowserAudioRedirection"/> class.</summary>
    internal WindowsBrowserAudioRedirection()
    {
    }

    /// <summary>
    /// Gets no open streams: Windows keeps no count of Chromium's redirected COM clients, whose last release COM decides,
    /// so no stream is reported open after CEF shutdown (as before the browser moved into Denice.Desktop).
    /// </summary>
    public int OpenStreams => 0;

    /// <inheritdoc />
    /// <remarks>
    /// The redirected objects reach the started core (<see cref="IMixer"/>) and the clock through the lookup, so the
    /// arguments are only checked.
    /// </remarks>
    public void Install(IMixer core, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(clock);
        if (_installed)
        {
            throw new InvalidOperationException("Browser audio redirection is already installed in this process.");
        }

        _installed = true;
        ServiceLookup.Get<ICefAudioImports>().Redirect(new CefAudioSink(), new WaveOutRedirection());
    }
}
