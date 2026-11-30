// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The Linux browser-audio redirection (<see cref="LinuxAudioRedirection"/>): libcef.so's PulseAudio streams
/// (<see cref="PulseRedirection"/>) and ALSA playback handles (<see cref="AlsaRedirection"/>) lead into the shared
/// <see cref="BrowserMixer"/>, played by DENICE's own output (<see cref="LinuxBrowserAudioMixer"/>).
/// </summary>
internal sealed class LinuxBrowserAudioRedirection : IBrowserAudioRedirection
{
    private LinuxBrowserAudioRedirection()
    {
    }

    /// <inheritdoc />
    public int OpenStreams => PulseRedirection.OpenStreams + AlsaRedirection.OpenStreams;

    /// <inheritdoc />
    public void Install(MixerCore core, TimeProvider clock) => LinuxAudioRedirection.Install(core);

    /// <summary>Creates the redirection.</summary>
    /// <returns>The redirection.</returns>
    internal static IBrowserAudioRedirection Create() => new LinuxBrowserAudioRedirection();
}
