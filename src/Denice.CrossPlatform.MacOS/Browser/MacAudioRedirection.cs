// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The macOS browser-audio redirection: every Chromium HAL output unit (<see cref="AudioOutputRedirection"/>) and page
/// speech (<see cref="SpeechRedirection"/>) go into the registered <see cref="MixerCore"/>, played by the registered
/// <see cref="MacMixerOutput"/>, the default-output unit DENICE opens through its own AudioToolbox imports. The output and
/// the redirected streams share the registered <see cref="CoreAudioCycle"/>, whose AudioTimeStamp each stream's callback
/// receives, so playback and recording carry identical audio.
/// </summary>
internal sealed class MacAudioRedirection : IBrowserAudioRedirection
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MacAudioRedirection"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal MacAudioRedirection()
    {
    }

    /// <inheritdoc />
    public int OpenStreams => ServiceLookup.Get<AudioOutputRedirection>().TrackedUnits;

    /// <inheritdoc />
    public void Install(MixerCore core, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(core);
        ServiceLookup.Get<AudioOutputRedirection>().Install();
        ServiceLookup.Get<SpeechRedirection>().Install(core);
    }
}
