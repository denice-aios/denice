// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The macOS audio diagnostics probe of a normal build: none, so every diagnostics call site does nothing. The audio
/// diagnostics build (DeniceAudioDiagnostics) compiles <c>Browser/Diagnostics/MacAudioDiagnostics.cs</c> in place of this
/// file.
/// </summary>
internal static class MacAudioDiagnostics
{
    /// <summary>Gets the diagnostics probe; a normal build has none.</summary>
    internal static ICoreAudioProbe? Probe => null;
}
