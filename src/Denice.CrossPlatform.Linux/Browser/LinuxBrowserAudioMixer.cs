// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Browser;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// Creates the Linux browser mixer: the shared <see cref="BrowserMixer"/> played by DENICE's own output, a
/// <see cref="LinuxPulseOutput"/> when a PulseAudio-compatible server answers and a <see cref="LinuxAlsaOutput"/> on the
/// ALSA default device otherwise. Every redirected Chromium stream is a source of the core, and the same mixed samples are
/// handed to the browser's audio sink on the main thread, so playback and recording carry identical audio.
/// </summary>
internal static class LinuxBrowserAudioMixer
{
    /// <summary>Creates a stopped mixer whose output is selected when it starts.</summary>
    /// <returns>The mixer.</returns>
    internal static BrowserMixer Create() => Create(
        clock => PulseConnection.TryOpen("DENICE browser audio", clock) is { } server ? new LinuxPulseOutput(server) : null,
        () => new LinuxAlsaOutput());

    /// <summary>Creates a stopped mixer with the given output choices.</summary>
    /// <param name="serverOutput">Returns an output on the PulseAudio-compatible server, or null when none answers.</param>
    /// <param name="deviceOutput">Returns the output used when no server answers.</param>
    /// <returns>The mixer.</returns>
    internal static BrowserMixer Create(Func<TimeProvider, IMixerOutput?> serverOutput, Func<IMixerOutput> deviceOutput)
    {
        ArgumentNullException.ThrowIfNull(serverOutput);
        ArgumentNullException.ThrowIfNull(deviceOutput);
        return BrowserMixer.Create((_, clock) => serverOutput(clock) ?? deviceOutput());
    }
}
