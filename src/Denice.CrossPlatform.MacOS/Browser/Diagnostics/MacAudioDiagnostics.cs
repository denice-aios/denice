// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The macOS audio diagnostics probe of the audio diagnostics build (DeniceAudioDiagnostics), compiled in place of the
/// normal build's <c>Browser/MacAudioDiagnostics.cs</c>: the one <see cref="CoreAudioDiagnostics"/> of the process.
/// </summary>
internal static class MacAudioDiagnostics
{
    /// <summary>Gets the diagnostics probe.</summary>
    internal static ICoreAudioProbe? Probe { get; } = new CoreAudioDiagnostics();
}
