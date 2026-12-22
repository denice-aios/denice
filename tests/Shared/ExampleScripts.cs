// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.IO;
using System.Text;

namespace Denice.Tests.Shared;

/// <summary>
/// The specification's example scripts that the native fixtures run, each one file (tests/Shared/Scripts, and the desktop
/// smoke's eng/desktop-smoke.yaml, which the Linux and Windows smoke launchers and the Rosetta probe run), embedded in each
/// test project that needs it under <c>Denice.Scripts.&lt;file&gt;</c>: the fixtures run them and the unit tests load the
/// same text, never a copy. The source file is linked into each test project that needs it.
/// </summary>
internal static class ExampleScripts
{
    /// <summary>
    /// Gets the desktop smoke run (eng/desktop-smoke.yaml): from the boot thump it pauses 2.5 seconds, then asks for the
    /// application's normal shutdown.
    /// </summary>
    internal static string DesktopSmoke => Read("desktop-smoke.yaml");

    /// <summary>
    /// Gets the Mac basic recording: the desktop smoke's document with its pause at two seconds, as the specification
    /// generates it for each selected pause.
    /// </summary>
    internal static string MacBasicRecording => Setting(DesktopSmoke, "seconds: 2.5", "seconds: 2");

    /// <summary>
    /// Gets the Mac recovery recording with two tones: once the boot show and its sound are over, the measurement mark, a
    /// one-second 440 Hz tone, the web server's crash, the wait for its observed recovery within 30 s, the tone again, then
    /// at least six seconds from the mark, then the application's stop.
    /// </summary>
    internal static string MacRecoveryWithTones => Read("mac-recovery-tones.yaml");

    /// <summary>Gets the Mac recovery recording without tones, the video-only variant.</summary>
    internal static string MacRecovery => Read("mac-recovery.yaml");

    /// <summary>
    /// Gets the Linux ramp recording: once the boot show and its sound are over, the measurement mark, three left-channel
    /// ramps on one context at 0.1, 2.5 and 3.2 seconds, ten seconds from the mark, then the application's stop.
    /// </summary>
    internal static string LinuxRamp => Read("linux-ramp.yaml");

    /// <summary>Gets the ScreenSlice run: 17 seconds of the driver's presses, its observations, the synchronization marker, stop.</summary>
    internal static string ScreenSlice => Read("screen-slice.yaml");

    /// <summary>Gets the DiagnosticsSlice run: Diagnostics opened, both cards, 20 seconds, the observer's evidence, stop.</summary>
    internal static string DiagnosticsSlice => Read("diagnostics-slice.yaml");

    /// <summary>
    /// Gets the Linux AudioContext warm-up run: the prepared one, whose first measured sequence reuses the context prepared
    /// during boot (<c>open: false</c>), or the cold and production-output one, which opens its own (<c>open: true</c>);
    /// otherwise the same document (linux-audio-warmup.yaml, whose first sequence's <c>open</c> is the word OPEN).
    /// </summary>
    /// <param name="prepared">Whether the first measured sequence reuses the prepared context.</param>
    /// <returns>The script.</returns>
    internal static string LinuxAudioWarmup(bool prepared) =>
        Setting(Read("linux-audio-warmup.yaml"), "open: OPEN", prepared ? "open: false" : "open: true");

    // The script with its one written value replaced; a script that no longer writes it is refused, never left as it is.
    private static string Setting(string script, string written, string replacement) =>
        script.Contains(written, StringComparison.Ordinal)
            ? script.Replace(written, replacement, StringComparison.Ordinal)
            : throw new InvalidOperationException($"The example script no longer writes {written}:\n{script}");

    // Reads one embedded script by its file name.
    private static string Read(string name)
    {
        string resource = "Denice.Scripts." + name;
        using Stream stream = typeof(ExampleScripts).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"{typeof(ExampleScripts).Assembly.GetName().Name} is missing its embedded script {resource}.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
