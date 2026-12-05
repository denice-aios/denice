// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Diagnostics;

/// <summary>
/// Registers the macOS browser-audio diagnostics probe (<see cref="CoreAudioDiagnostics"/>) as the browser audio's
/// <see cref="ICoreAudioProbe"/>. This assembly references the macOS platform, so the platform's own Register cannot call
/// it: a run that wants the diagnostics registers it in a layer above the platform's, replacing the normal run's probe.
/// </summary>
internal static class Registration
{
    /// <summary>Registers this assembly's services.</summary>
    /// <param name="r">The registrar.</param>
    internal static void Register(Registrar r)
    {
        ArgumentNullException.ThrowIfNull(r);
        r.Shared<ICoreAudioProbe>(_ =>
        {
            // The probe also receives the redirection's trace, for the rest of the process.
            var probe = new CoreAudioDiagnostics();
            AudioTrace.Use(probe);
            return probe;
        });
    }
}
