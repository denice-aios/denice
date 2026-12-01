// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The macOS browser-audio redirection: every Chromium HAL output unit (<see cref="AudioOutputRedirection"/>) and page
/// speech (<see cref="SpeechRedirection"/>) go into the shared <see cref="BrowserMixer"/>, played by a
/// <see cref="MacMixerOutput"/>, the default-output unit DENICE opens through its own AudioToolbox imports. The output and
/// the redirected streams share one <see cref="CoreAudioCycle"/>, whose AudioTimeStamp each stream's callback receives,
/// so playback and recording carry identical audio.
/// </summary>
internal sealed class MacAudioRedirection : IBrowserAudioRedirection
{
    private MacAudioRedirection()
    {
    }

    /// <inheritdoc />
    public int OpenStreams => AudioOutputRedirection.TrackedUnits;

    /// <summary>Gets the Core Audio cycle the mixer's output renders and every redirected stream reads.</summary>
    internal CoreAudioCycle Cycle { get; } = new();

    /// <inheritdoc />
    public void Install(MixerCore core, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(core);
        AudioOutputRedirection.Install(core, Cycle);
        SpeechRedirection.Install(core);
    }

    /// <summary>Creates the redirection.</summary>
    /// <returns>The redirection.</returns>
    internal static MacAudioRedirection Create() => new();

    /// <summary>Creates a stopped mixer whose output is the default output device (<see cref="MacMixerOutput"/>).</summary>
    /// <returns>The mixer.</returns>
    internal BrowserMixer CreateMixer() => CreateMixer(cycle => new MacMixerOutput(cycle));

    /// <summary>Creates a stopped mixer whose output the given factory creates when the mixer starts.</summary>
    /// <param name="createOutput">Creates the output for this redirection's Core Audio cycle; the output renders each cycle through it.</param>
    /// <returns>The mixer.</returns>
    internal BrowserMixer CreateMixer(Func<CoreAudioCycle, IMixerOutput> createOutput)
    {
        ArgumentNullException.ThrowIfNull(createOutput);
        return BrowserMixer.Create((_, _) => createOutput(Cycle));
    }
}
