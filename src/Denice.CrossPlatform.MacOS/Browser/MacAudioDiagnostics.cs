// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The macOS browser audio's diagnostics probe: none unless a run installs one (the Denice.CrossPlatform.MacOS.Diagnostics
/// assembly), so every diagnostics call site does nothing in a normal run.
/// </summary>
internal static class MacAudioDiagnostics
{
    private static ICoreAudioProbe? probe;

    /// <summary>Gets the installed diagnostics probe, or null.</summary>
    internal static ICoreAudioProbe? Probe => Volatile.Read(ref probe);

    /// <summary>Installs the diagnostics probe, which also receives the redirection's trace (<see cref="AudioTrace"/>).</summary>
    /// <param name="installed">The probe, or null to stop the diagnostics and the trace.</param>
    internal static void Use(ICoreAudioProbe? installed)
    {
        Volatile.Write(ref probe, installed);
        AudioTrace.Use(installed);
    }
}
