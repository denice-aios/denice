// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The availability seam of Linux page speech (linux-speech-route). DENICE ships no speech engine yet: the speech helper
/// and its synthesis dependency are a separate decision. So there is no engine, the browser loads no speech extension, and
/// pages keep Chromium's normal Linux behaviour of no voices. Only tests supply an engine.
/// </summary>
internal static class LinuxSpeechEngines
{
    /// <summary>Creates the installation's speech engine.</summary>
    /// <returns>Null: no speech engine is shipped.</returns>
    internal static ISpeechEngine? Create() => null;
}
